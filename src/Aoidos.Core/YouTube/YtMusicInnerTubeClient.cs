using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Services;

namespace Aoidos.Core.YouTube;

public sealed record AccountConnectResult(bool Success, string? AccountName, string? ErrorMessage, bool Unreachable = false);

/// <summary>
/// Real native YouTube Music InnerTube API client (zero Chromium/WebView).
/// </summary>
public sealed partial class YtMusicInnerTubeClient : IYtMusicClient, IDisposable
{
    private const string Origin = "https://music.youtube.com";
    private const string ClientVersion = "1.20250201.01.00";
    private const int MaxExtraHomePages = 3;

    private static readonly string[] PaletteStarts =
        ["#2B323D", "#22332F", "#382C22", "#262E3E", "#332833", "#2A3538"];
    private static readonly string[] PaletteEnds =
        ["#101318", "#0E1414", "#141110", "#0F1218", "#141016", "#0F1416"];
    private static readonly string[] PaletteAccents =
        ["#D4A574", "#7FA89B", "#8FA4BC", "#C79B7A", "#93A89E", "#A49BBF"];

    private readonly HttpClient _http;
    private DateTime _signedOutSearchPausedUntil;
    private readonly LocalSessionStore? _sessionStore;
    private YouTubeAuthSession? _session;
    private List<Track> _cachedTracks = [];
    private IReadOnlyList<Track>? _cachedHistory;
    private IReadOnlyList<Playlist>? _cachedUserPlaylists;
    private readonly HashSet<string> _homeSeenTitles = new(StringComparer.OrdinalIgnoreCase);
    private string? _homeContinuation;
    private int _homeExtraPages;

    public YtMusicInnerTubeClient(YouTubeAuthSession? session = null, LocalSessionStore? sessionStore = null)
    {
        _session = session;
        _sessionStore = sessionStore;
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 4,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri(Origin),
            Timeout = TimeSpan.FromSeconds(18)
        };
    }

    public bool IsConnected => _session is { IsValid: true };
    public string? AccountName => _session?.AccountName;

    public void SetSession(YouTubeAuthSession? session)
    {
        _session = session;
        _cachedTracks.Clear();
        _cachedHistory = null;
        _cachedUserPlaylists = null;
        _homeContinuation = null;
        _homeExtraPages = 0;
        _homeSeenTitles.Clear();
    }

    public async Task<AccountConnectResult> VerifyAndConnectAsync(YouTubeAuthSession session, CancellationToken ct = default)
    {
        if (!session.IsValid)
        {
            return new AccountConnectResult(false, null, "Cookie inválido: não foi encontrado SAPISID / __Secure-3PAPISID.");
        }

        var previous = _session;
        _session = session;

        try
        {
            var menuDoc = await PostInnerTubeAsync("/youtubei/v1/account/account_menu", new JsonObject(), ct, allowCookiePersist: false);
            var accountName = menuDoc is null ? null : ExtractAccountName(menuDoc.RootElement);
            var isLoggedIn = menuDoc is not null && IsResponseLoggedIn(menuDoc.RootElement);

            if (!isLoggedIn || string.IsNullOrWhiteSpace(accountName))
            {
                _session = previous;
                return new AccountConnectResult(false, null, "Sessão expirada ou não autenticada no YouTube Music. Clique em Conectar para renovar.");
            }

            session.AccountName = accountName;
            session.SavedAt = DateTimeOffset.UtcNow;
            _sessionStore?.Save(session);
            return new AccountConnectResult(true, accountName, null);
        }
        catch (Exception ex)
        {
            _session = previous;
            return new AccountConnectResult(false, null, $"Erro ao conectar: {ex.Message}", Unreachable: true);
        }
    }

    public bool HasMoreHomeSections =>
        !string.IsNullOrWhiteSpace(_homeContinuation) && _homeExtraPages < MaxExtraHomePages;

    public async Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        var homeTask = PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_home"
        }, ct, Access.AccountIfAny);
        var historyTask = GetHistoryTracksAsync(ct);
        await Task.WhenAll(homeTask, historyTask).ConfigureAwait(false);

        _homeContinuation = null;
        _homeExtraPages = 0;
        _homeSeenTitles.Clear();

        var shelves = new List<HomeSection>();
        if (homeTask.Result is { } home)
        {
            shelves = ParseHomeShelves(home.RootElement);
            _homeContinuation = ExtractContinuationToken(home.RootElement);
        }

        // The first shelf made mostly of songs ("Ouvir de novo" / "Escolhas rápidas") feeds the quick-pick grid
        var quickShelf = shelves.FirstOrDefault(s => s.Cards.Count(c => c.Track is not null) * 2 > s.Cards.Count);
        var quickPicks = quickShelf?.Cards.Where(c => c.Track is not null).Select(c => c.Track!).ToList() ?? [];
        if (quickPicks.Count > 0)
            _cachedTracks = quickPicks;

        var sections = new List<HomeSection>(shelves.Count + 2);
        if (quickPicks.Count > 0)
        {
            sections.Add(new HomeSection
            {
                Id = "yt-quick-picks",
                Title = IsConnected ? "Ouvir novamente" : "Para começar",
                Subtitle = IsConnected ? "Direto do seu feed do YouTube Music" : "Em alta no YouTube Music",
                Layout = HomeSectionLayout.QuickPicksGrid,
                SourceId = "youtube-music",
                Tracks = quickPicks
            });
        }

        sections.AddRange(shelves.Where(s => !ReferenceEquals(s, quickShelf)));

        var likedOrTop = IsConnected ? await GetMostPlayedAsync(ct).ConfigureAwait(false) : [];
        if (likedOrTop.Count > 0)
        {
            sections.Add(new HomeSection
            {
                Id = "yt-most-played",
                Title = "Mais ouvidas",
                Subtitle = "Histórico recente e favoritas",
                Layout = HomeSectionLayout.RankedTrackList,
                SourceId = "youtube-music",
                Tracks = likedOrTop.Take(8).ToList()
            });
        }

        return sections;
    }

    /// <summary>
    /// Fetches the next page of the home feed (one small request), or an empty list when there is nothing left.
    /// </summary>
    public async Task<IReadOnlyList<HomeSection>> GetMoreHomeSectionsAsync(CancellationToken ct = default)
    {
        if (!HasMoreHomeSections)
            return [];

        var token = _homeContinuation;
        _homeExtraPages++;

        var doc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["continuation"] = token
        }, ct, Access.AccountIfAny).ConfigureAwait(false);

        if (doc is null)
        {
            _homeContinuation = null;
            return [];
        }

        _homeContinuation = ExtractContinuationToken(doc.RootElement);
        return ParseHomeShelves(doc.RootElement);
    }

    private List<HomeSection> ParseHomeShelves(JsonElement root)
    {
        var sections = new List<HomeSection>();

        foreach (var shelf in FindElementsByKey(root, "musicCarouselShelfRenderer"))
        {
            if (!TryGetPath(shelf, "header", "musicCarouselShelfBasicHeaderRenderer", out var header) ||
                !shelf.TryGetProperty("contents", out var contents) ||
                contents.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var title = header.TryGetProperty("title", out var titleEl) ? ExtractText(titleEl) : null;
            if (string.IsNullOrWhiteSpace(title))
                continue;

            var cards = new List<HomeCard>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in contents.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                HomeCard? card = null;
                if (item.TryGetProperty("musicResponsiveListItemRenderer", out var rowObj) &&
                    rowObj.ValueKind == JsonValueKind.Object)
                {
                    if (ParseTrackFromResponsiveItem(rowObj) is { } rowTrack)
                        card = new HomeCard(null, rowTrack);
                }
                else if (item.TryGetProperty("musicTwoRowItemRenderer", out var cardObj) &&
                         cardObj.ValueKind == JsonValueKind.Object)
                {
                    if (ParseTrackFromTwoRowItem(cardObj) is { } cardTrack)
                        card = new HomeCard(null, cardTrack);
                    else if (ParsePlaylistFromTwoRowItem(cardObj, title) is { } pl && IsOpenableHomePlaylist(pl.Id))
                        card = new HomeCard(pl, null);
                }

                if (card is not null && seen.Add(card.Id))
                    cards.Add(card);
            }

            if (cards.Count == 0 || !_homeSeenTitles.Add(title))
                continue;

            sections.Add(new HomeSection
            {
                Id = $"yt-shelf:{title.ToLowerInvariant()}",
                Title = title,
                Subtitle = "YouTube Music",
                Layout = HomeSectionLayout.PlaylistCarousel,
                SourceId = "youtube-music",
                Cards = cards
            });
        }

        return sections;
    }

    // Podcast shows (MPSP) and episodes (MPED) have no track list the app can open
    private static bool IsOpenableHomePlaylist(string browseId) =>
        browseId.StartsWith("VL", StringComparison.OrdinalIgnoreCase) ||
        browseId.StartsWith("MPRE", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        if (_cachedUserPlaylists is not null)
            return _cachedUserPlaylists;

        var doc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_liked_playlists"
        }, ct);

        var result = new List<Playlist>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (doc is not null)
        {
            foreach (var card in FindElementsByKey(doc.RootElement, "musicTwoRowItemRenderer"))
            {
                if (card.ValueKind != JsonValueKind.Object)
                    continue;

                var pl = ParsePlaylistFromTwoRowItem(card, "Sua biblioteca");
                if (pl is not null && seen.Add(pl.Id))
                    result.Add(pl);
            }
        }

        if (result.All(p => !p.IsLikedCollection))
        {
            result.Insert(0, new Playlist
            {
                Id = "VLLM",
                Title = "Músicas Curtidas",
                Subtitle = "YouTube Music",
                Description = "Faixas marcadas como gostei na sua conta do YouTube Music.",
                Category = "Biblioteca",
                Tracks = Array.Empty<Track>(),
                IsLikedCollection = true,
                AccentHex = "#7FA89B",
                CoverStartHex = "#1E3631",
                CoverEndHex = "#101417",
                Monogram = "★"
            });
        }

        _cachedUserPlaylists = result;
        return result;
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
        var browseId = playlistId.StartsWith("VL", StringComparison.OrdinalIgnoreCase) ||
                       playlistId.StartsWith("FE", StringComparison.OrdinalIgnoreCase) ||
                       playlistId.StartsWith("MPRE", StringComparison.OrdinalIgnoreCase)
            ? playlistId
            : $"VL{playlistId}";

        var doc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = browseId
        }, ct, Access.AccountIfAny);

        if (doc is null)
            return null;

        var root = doc.RootElement;
        var respHeader = FindFirstElementByKey(root, "musicResponsiveHeaderRenderer");
        var detailHeader = FindFirstElementByKey(root, "musicDetailHeaderRenderer");

        string? title = null;
        if (respHeader is { } rh && rh.TryGetProperty("title", out var rhTitle))
            title = ExtractText(rhTitle);
        if (title is null && detailHeader is { } dh && dh.TryGetProperty("title", out var dhTitle))
            title = ExtractText(dhTitle);
        title ??= playlistId == "VLLM" ? "Músicas Curtidas" : "Playlist";

        string? description = null;
        if (respHeader is { } rh2 && TryGetPath(rh2, "description", "musicDescriptionShelfRenderer", "description", out var descEl))
            description = ExtractText(descEl);
        description ??= "Carregada diretamente do YouTube Music.";

        string? thumb = null;
        if (respHeader is { } rh3 && rh3.TryGetProperty("thumbnail", out var rhThumb))
            thumb = ExtractThumbnailUrl(rhThumb);
        if (thumb is null && detailHeader is { } dh2 && dh2.TryGetProperty("thumbnail", out var dhThumb))
            thumb = ExtractThumbnailUrl(dhThumb);

        var tracks = ExtractTracksFromBrowse(root);
        var seen = new HashSet<string>(tracks.Select(t => t.Id), StringComparer.Ordinal);
        var continuation = ExtractContinuationToken(root);
        int pages = 0;

        while (!string.IsNullOrWhiteSpace(continuation) && pages++ < 15)
        {
            var nextDoc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
            {
                ["continuation"] = continuation
            }, ct, Access.AccountIfAny).ConfigureAwait(false);

            if (nextDoc is null)
                break;

            var pageTracks = ExtractTracksFromBrowse(nextDoc.RootElement);
            int added = 0;
            foreach (var t in pageTracks)
            {
                if (seen.Add(t.Id))
                {
                    tracks.Add(t);
                    added++;
                }
            }

            if (added == 0)
                break;

            continuation = ExtractContinuationToken(nextDoc.RootElement);
        }

        var hash = Math.Abs(playlistId.GetHashCode());

        return new Playlist
        {
            Id = playlistId,
            Title = title,
            Subtitle = "YouTube Music",
            Description = description,
            Category = "Playlist",
            Tracks = tracks,
            IsLikedCollection = playlistId.Equals("VLLM", StringComparison.OrdinalIgnoreCase) || playlistId.Equals("LM", StringComparison.OrdinalIgnoreCase),
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(title),
            ArtworkUrl = thumb
        };
    }

    public async Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default)
    {
        var history = await GetHistoryTracksAsync(ct);
        if (history.Count > 0)
            return history;

        var liked = await GetLikedTracksAsync(ct);
        if (liked.Count > 0)
            return liked;

        return _cachedTracks;
    }

    public async Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default)
    {
        var doc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_liked_videos"
        }, ct);

        if (doc is null)
            return [];

        var tracks = ExtractTracksFromBrowse(doc.RootElement);
        var seen = new HashSet<string>(tracks.Select(t => t.Id), StringComparer.Ordinal);
        var continuation = ExtractContinuationToken(doc.RootElement);
        int pages = 0;

        while (!string.IsNullOrWhiteSpace(continuation) && pages++ < 10)
        {
            var nextDoc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
            {
                ["continuation"] = continuation
            }, ct).ConfigureAwait(false);

            if (nextDoc is null)
                break;

            var pageTracks = ExtractTracksFromBrowse(nextDoc.RootElement);
            int added = 0;
            foreach (var t in pageTracks)
            {
                if (seen.Add(t.Id))
                {
                    tracks.Add(t);
                    added++;
                }
            }

            if (added == 0)
                break;

            continuation = ExtractContinuationToken(nextDoc.RootElement);
        }

        foreach (var t in tracks) t.IsLiked = true;
        return tracks;
    }

    public async Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        if (_cachedHistory is not null)
            return _cachedHistory;

        var doc = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_history"
        }, ct);

        _cachedHistory = doc is null ? [] : ExtractTracksFromBrowse(doc.RootElement);
        return _cachedHistory;
    }

    /// <summary>
    /// Only catalog songs, without user uploads (the "Músicas" tab of YouTube Music). Asked without the account first:
    /// signed-in results are personalized to the point of leaving out the very song that was typed.
    /// </summary>
    public async Task<IReadOnlyList<Track>> SearchSongsAsync(string query, CancellationToken ct = default)
    {
        Task<JsonResponse?> PostAsync(Access access, CancellationToken token) => PostInnerTubeAsync("/youtubei/v1/search", new JsonObject
        {
            ["query"] = query,
            ["params"] = "EgWKAQIIAWoMEA4QChADEAQQCRAF"
        }, token, access);

        JsonResponse? doc = null;
        if (DateTime.UtcNow >= _signedOutSearchPausedUntil)
        {
            var refused = false;
            try
            {
                // Someone is waiting for the song to start, and the account can answer instead when there is one
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(IsConnected ? 4 : 12));
                doc = await PostAsync(Access.SignedOut, limit.Token).ConfigureAwait(false);
                refused = doc is null;
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }

            // YouTube refuses signed-out searches for a while when it gets too many; asking again would only prolong it.
            // Without an account there is no other way to find songs, so then it is only a short break.
            if (doc is null && IsConnected)
                _signedOutSearchPausedUntil = DateTime.UtcNow.AddHours(1);
            else if (refused)
                _signedOutSearchPausedUntil = DateTime.UtcNow.AddMinutes(1);
        }

        doc ??= await PostAsync(Access.AccountOnly, ct).ConfigureAwait(false);
        return doc is null ? [] : ExtractTracksFromBrowse(doc.RootElement);
    }

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
            return new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>());

        var doc = await PostInnerTubeAsync("/youtubei/v1/search", new JsonObject
        {
            ["query"] = q
        }, ct, Access.AccountIfAny);

        if (doc is null)
            return new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>());

        var root = doc.RootElement;
        var tracks = ExtractTracksFromBrowse(root);
        if (ParseTopResult(root) is { } top)
        {
            tracks.RemoveAll(t => t.Id == top.Id);
            tracks.Insert(0, top);
        }

        var playlists = new List<Playlist>();
        var seenPl = new HashSet<string>(StringComparer.Ordinal);

        foreach (var obj in FindElementsByKey(root, "musicResponsiveListItemRenderer"))
        {
            if (obj.ValueKind != JsonValueKind.Object)
                continue;

            if (!TryGetPath(obj, "navigationEndpoint", "browseEndpoint", "browseId", out var browseEl) ||
                browseEl.ValueKind != JsonValueKind.String)
                continue;

            var browseId = browseEl.GetString();
            if (string.IsNullOrWhiteSpace(browseId))
                continue;

            if (browseId.StartsWith("VL", StringComparison.OrdinalIgnoreCase) ||
                browseId.StartsWith("MPRE", StringComparison.OrdinalIgnoreCase))
            {
                var title = ExtractFlexColumnText(obj, 0) ?? "Playlist";
                var subtitle = ExtractFlexColumnText(obj, 1) ?? "YouTube Music";
                var thumb = obj.TryGetProperty("thumbnail", out var th) ? ExtractThumbnailUrl(th) : null;
                var hash = Math.Abs(browseId.GetHashCode());

                if (seenPl.Add(browseId))
                {
                    playlists.Add(new Playlist
                    {
                        Id = browseId,
                        Title = title,
                        Subtitle = subtitle,
                        Description = subtitle,
                        Category = "Resultado",
                        Tracks = Array.Empty<Track>(),
                        AccentHex = PaletteAccents[hash % PaletteAccents.Length],
                        CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
                        CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
                        Monogram = MakeMonogram(title),
                        ArtworkUrl = thumb
                    });
                }
            }
        }

        return new SearchResult(q, tracks.FirstOrDefault(), tracks, playlists);
    }

    public Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default) =>
        GetRadioAsync(seedTrack, maxTracks: 22, ct);

    /// <summary>One request returns up to 50 songs that go well with the seed.</summary>
    public async Task<IReadOnlyList<Track>> GetRadioAsync(Track seedTrack, int maxTracks, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(seedTrack.Id))
            return Array.Empty<Track>();

        var doc = await PostInnerTubeAsync("/youtubei/v1/next", new JsonObject
        {
            ["videoId"] = seedTrack.Id,
            ["playlistId"] = $"RDAMVM{seedTrack.Id}",
            ["enablePersistentPlaylistPanel"] = true,
            ["isAudioOnly"] = true
        }, ct, Access.AccountIfAny);

        if (doc is null)
            return Array.Empty<Track>();

        var result = new List<Track>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { seedTrack.Id };
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            NormalizeTrackKey(seedTrack.Title, seedTrack.Artist)
        };

        foreach (var obj in FindPanelRenderersWithoutCounterparts(doc.RootElement))
        {
            if (obj.ValueKind != JsonValueKind.Object)
                continue;

            var videoId = obj.TryGetProperty("videoId", out var vidEl) && vidEl.ValueKind == JsonValueKind.String
                ? vidEl.GetString()
                : null;
            var title = obj.TryGetProperty("title", out var titleEl) ? ExtractText(titleEl) : null;
            if (string.IsNullOrWhiteSpace(videoId) || string.IsNullOrWhiteSpace(title))
                continue;

            if (!seenIds.Add(videoId))
                continue;

            var byline = (obj.TryGetProperty("shortBylineText", out var sb) ? ExtractText(sb) : null)
                         ?? (obj.TryGetProperty("longBylineText", out var lb) ? ExtractText(lb) : null)
                         ?? "YouTube Music";
            var bylineParts = byline.Split("•", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var artist = bylineParts.Length > 0 ? bylineParts[0] : "YouTube Music";
            var album = bylineParts.Skip(1).FirstOrDefault(p => !IsNoiseMetadata(p)) ?? "Rádio";

            var dedupeKey = NormalizeTrackKey(title, artist);
            if (!seenKeys.Add(dedupeKey))
                continue;

            var dur = ParseDuration(obj.TryGetProperty("lengthText", out var lt) ? ExtractText(lt) : null);
            var thumb = obj.TryGetProperty("thumbnail", out var th) ? ExtractThumbnailUrl(th) : null;
            var hash = Math.Abs(videoId.GetHashCode());

            result.Add(new Track
            {
                Id = videoId,
                Title = title,
                Artist = artist,
                Album = album,
                Duration = dur,
                PlayCount = 0,
                IsLiked = false,
                MoodTag = "Radio",
                ArtworkUrl = thumb,
                AccentHex = PaletteAccents[hash % PaletteAccents.Length],
                CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
                CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
                Monogram = MakeMonogram(title),
                QualityLabel = "YT Music"
            });

            if (result.Count >= maxTracks)
                break;
        }

        return result;
    }

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default)
    {
        var existing = _cachedTracks.FirstOrDefault(t => t.Id == trackId);
        if (existing is not null)
        {
            existing.IsLiked = !existing.IsLiked;
            return Task.FromResult(existing.IsLiked);
        }

        return Task.FromResult(true);
    }

    private enum Access
    {
        /// <summary>Private to the account. Signed out, no request is made.</summary>
        AccountOnly,
        /// <summary>Public, and personalized when there is an account.</summary>
        AccountIfAny,
        SignedOut
    }

    private async Task<JsonResponse?> PostInnerTubeAsync(string endpoint, JsonObject body, CancellationToken ct, Access access = Access.AccountOnly, bool allowCookiePersist = true)
    {
        var session = access != Access.SignedOut && _session is { IsValid: true } ? _session : null;
        if (access == Access.AccountOnly && session is null)
            return null;

        body["context"] = new JsonObject
        {
            ["client"] = new JsonObject
            {
                ["clientName"] = "WEB_REMIX",
                ["clientVersion"] = ClientVersion,
                ["hl"] = "pt",
                ["gl"] = "BR"
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}?prettyPrint=false")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };

        var ua = string.IsNullOrWhiteSpace(session?.UserAgent)
            ? YouTubeAuthSession.DefaultUserAgent
            : session.UserAgent;

        request.Headers.TryAddWithoutValidation("User-Agent", ua);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("Referer", Origin + "/");
        request.Headers.TryAddWithoutValidation("X-Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "67");
        request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", ClientVersion);

        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", session.AuthUserIndex ?? "0");
            request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);

            var auth = session.BuildAuthorizationHeader(Origin);
            if (!string.IsNullOrEmpty(auth))
                request.Headers.TryAddWithoutValidation("Authorization", auth);
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (allowCookiePersist &&
            response.IsSuccessStatusCode &&
            session is not null &&
            response.Headers.TryGetValues("Set-Cookie", out var setCookies) &&
            session.MergeSetCookies(setCookies))
        {
            _sessionStore?.Save(session);
        }

        if (!response.IsSuccessStatusCode)
            return null;

        return await JsonResponse.ReadAsync(response.Content, ct).ConfigureAwait(false);
    }

    private static string? ExtractContinuationToken(JsonElement root)
    {
        foreach (var ncd in FindElementsByKey(root, "nextContinuationData"))
        {
            if (ncd.ValueKind == JsonValueKind.Object &&
                ncd.TryGetProperty("continuation", out var cEl) &&
                cEl.ValueKind == JsonValueKind.String)
            {
                var token = cEl.GetString();
                if (!string.IsNullOrWhiteSpace(token))
                    return token;
            }
        }

        foreach (var cc in FindElementsByKey(root, "continuationCommand"))
        {
            if (cc.ValueKind == JsonValueKind.Object &&
                cc.TryGetProperty("token", out var tEl) &&
                tEl.ValueKind == JsonValueKind.String)
            {
                var token = tEl.GetString();
                if (!string.IsNullOrWhiteSpace(token))
                    return token;
            }
        }

        return null;
    }

    private List<Track> ExtractTracksFromBrowse(JsonElement root)
    {
        var tracks = new List<Track>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var obj in FindElementsByKey(root, "musicResponsiveListItemRenderer"))
        {
            if (obj.ValueKind != JsonValueKind.Object)
                continue;

            var track = ParseTrackFromResponsiveItem(obj);
            if (track is not null && seen.Add(track.Id))
                tracks.Add(track);
        }

        return tracks;
    }

    private static readonly HashSet<string> ResultKinds = new(StringComparer.OrdinalIgnoreCase) { "Música", "Vídeo", "Song", "Video" };

    /// <summary>The best result comes in a card of its own and is left out of the list below it.</summary>
    private Track? ParseTopResult(JsonElement root)
    {
        if (FindFirstElementByKey(root, "musicCardShelfRenderer") is not { ValueKind: JsonValueKind.Object } card ||
            !card.TryGetProperty("title", out var titleEl) ||
            ExtractText(titleEl) is not { } title ||
            FindFirstStringByKey(titleEl, "videoId") is not { Length: > 0 } videoId) // artists and albums have none
            return null;

        var subtitle = card.TryGetProperty("subtitle", out var sub) ? ExtractText(sub) : null;
        return MakeTrack(videoId, title, subtitle ?? "YouTube Music", null, null, card);
    }

    private Track? ParseTrackFromResponsiveItem(JsonElement obj)
    {
        string? videoId = null;
        if (TryGetPath(obj, "playlistItemData", "videoId", out var vidEl) && vidEl.ValueKind == JsonValueKind.String)
            videoId = vidEl.GetString();
        videoId ??= FindFirstStringByKey(obj, "videoId");

        if (string.IsNullOrWhiteSpace(videoId))
            return null;

        var title = ExtractFlexColumnText(obj, 0);
        if (string.IsNullOrWhiteSpace(title))
            return null;

        return MakeTrack(
            videoId,
            title,
            ExtractFlexColumnText(obj, 1) ?? "YouTube Music",
            ExtractFlexColumnText(obj, 2),
            ExtractFixedColumnText(obj, 0),
            obj);
    }

    private static Track MakeTrack(string videoId, string title, string metaRaw, string? albumColumn, string? durationColumn, JsonElement obj)
    {
        var parts = metaRaw.Split("•", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        // Mixed search results start with the kind of result: "Música • Artista • Álbum"
        if (parts.Length > 1 && ResultKinds.Contains(parts[0]))
            parts = parts[1..];
        var artist = parts.Length > 0 ? parts[0] : "YouTube Music";

        var candidateAlbum = parts.Skip(1).FirstOrDefault(p => !IsNoiseMetadata(p))
                             ?? albumColumn;
        var album = !string.IsNullOrWhiteSpace(candidateAlbum) && !IsNoiseMetadata(candidateAlbum)
            ? candidateAlbum
            : "Single";

        var durationText = durationColumn
                           ?? parts.FirstOrDefault(p => p.Contains(':'));
        var duration = ParseDuration(durationText);

        var thumb = obj.TryGetProperty("thumbnail", out var th) ? ExtractThumbnailUrl(th) : null;
        var hash = Math.Abs(videoId.GetHashCode());

        return new Track
        {
            Id = videoId,
            Title = title,
            Artist = artist,
            Album = album,
            Duration = duration,
            PlayCount = 0,
            IsLiked = false,
            MoodTag = "YouTube",
            ArtworkUrl = thumb,
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(title),
            QualityLabel = "YT Music"
        };
    }

    /// <summary>Songs and videos shown as cards ("Ouvir de novo", "Favoritos antigos") link to a watchEndpoint.</summary>
    private static Track? ParseTrackFromTwoRowItem(JsonElement obj)
    {
        if (!TryGetPath(obj, "navigationEndpoint", "watchEndpoint", out var watch) ||
            watch.ValueKind != JsonValueKind.Object ||
            !watch.TryGetProperty("videoId", out var vidEl) || vidEl.ValueKind != JsonValueKind.String)
            return null;

        if (FindFirstStringByKey(watch, "musicVideoType") is { } videoType &&
            videoType.Contains("PODCAST", StringComparison.OrdinalIgnoreCase))
            return null;

        var videoId = vidEl.GetString();
        var title = obj.TryGetProperty("title", out var titleEl) ? ExtractText(titleEl) : null;
        if (string.IsNullOrWhiteSpace(videoId) || string.IsNullOrWhiteSpace(title))
            return null;

        var meta = (obj.TryGetProperty("subtitle", out var subEl) ? ExtractText(subEl) : null) ?? string.Empty;
        var artist = meta
            .Split("•", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(p => !IsNoiseMetadata(p)) ?? "YouTube Music";
        var thumb = obj.TryGetProperty("thumbnailRenderer", out var th) ? ExtractThumbnailUrl(th) : null;
        var hash = Math.Abs(videoId.GetHashCode());

        return new Track
        {
            Id = videoId,
            Title = title,
            Artist = artist,
            Album = "YouTube Music",
            Duration = TimeSpan.Zero, // Cards carry no length; the player fills it in on playback
            MoodTag = "YouTube",
            ArtworkUrl = thumb,
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(title),
            QualityLabel = "YT Music"
        };
    }

    private Playlist? ParsePlaylistFromTwoRowItem(JsonElement obj, string category)
    {
        if (!TryGetPath(obj, "navigationEndpoint", "browseEndpoint", "browseId", out var browseEl) ||
            browseEl.ValueKind != JsonValueKind.String)
            return null;

        var browseId = browseEl.GetString();
        var title = obj.TryGetProperty("title", out var titleEl) ? ExtractText(titleEl) : null;
        if (string.IsNullOrWhiteSpace(browseId) || string.IsNullOrWhiteSpace(title))
            return null;

        if (browseId.StartsWith("UC", StringComparison.OrdinalIgnoreCase))
            return null;

        var subtitle = (obj.TryGetProperty("subtitle", out var subEl) ? ExtractText(subEl) : null) ?? "YouTube Music";
        var thumb = obj.TryGetProperty("thumbnailRenderer", out var th) ? ExtractThumbnailUrl(th) : null;
        var hash = Math.Abs(browseId.GetHashCode());

        return new Playlist
        {
            Id = browseId,
            Title = title,
            Subtitle = subtitle,
            Description = subtitle,
            Category = string.IsNullOrWhiteSpace(category) ? "Playlist" : category,
            Tracks = Array.Empty<Track>(),
            IsLikedCollection = browseId.Equals("VLLM", StringComparison.OrdinalIgnoreCase),
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(title),
            ArtworkUrl = thumb
        };
    }

    private static bool IsResponseLoggedIn(JsonElement root)
    {
        if (FindFirstElementByKey(root, "activeAccountHeaderRenderer").HasValue)
            return true;

        foreach (var param in FindElementsByKey(root, "params"))
        {
            if (param.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var entry in param.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == "logged_in" &&
                    entry.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() == "1")
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? ExtractAccountName(JsonElement root)
    {
        var header = FindFirstElementByKey(root, "activeAccountHeaderRenderer");
        if (header is { } h && h.TryGetProperty("accountName", out var nameEl))
            return ExtractText(nameEl);
        return null;
    }

    private static string? ExtractFlexColumnText(JsonElement item, int index)
    {
        if (!item.TryGetProperty("flexColumns", out var cols) || cols.ValueKind != JsonValueKind.Array)
            return null;

        int i = 0;
        foreach (var col in cols.EnumerateArray())
        {
            if (i++ == index)
            {
                return TryGetPath(col, "musicResponsiveListItemFlexColumnRenderer", "text", out var textEl)
                    ? ExtractText(textEl)
                    : null;
            }
        }
        return null;
    }

    private static string? ExtractFixedColumnText(JsonElement item, int index)
    {
        if (!item.TryGetProperty("fixedColumns", out var cols) || cols.ValueKind != JsonValueKind.Array)
            return null;

        int i = 0;
        foreach (var col in cols.EnumerateArray())
        {
            if (i++ == index)
            {
                return TryGetPath(col, "musicResponsiveListItemFixedColumnRenderer", "text", out var textEl)
                    ? ExtractText(textEl)
                    : null;
            }
        }
        return null;
    }

    private static string? ExtractText(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object)
            return null;

        if (node.TryGetProperty("simpleText", out var sv) && sv.ValueKind == JsonValueKind.String)
            return sv.GetString();

        if (node.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var r in runs.EnumerateArray())
            {
                if (r.ValueKind == JsonValueKind.Object &&
                    r.TryGetProperty("text", out var t) &&
                    t.ValueKind == JsonValueKind.String)
                {
                    sb.Append(t.GetString());
                }
            }
            var str = sb.ToString().Trim();
            return str.Length > 0 ? str : null;
        }

        return null;
    }

    private static string? ExtractThumbnailUrl(JsonElement node)
    {
        var thumbs = FindFirstElementByKey(node, "thumbnails");
        if (thumbs is not { ValueKind: JsonValueKind.Array } arr)
            return null;

        string? best = null;
        foreach (var entry in arr.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object &&
                entry.TryGetProperty("url", out var urlEl) &&
                urlEl.ValueKind == JsonValueKind.String)
            {
                best = urlEl.GetString();
            }
        }

        if (string.IsNullOrWhiteSpace(best))
            return null;

        if (best.StartsWith("//"))
            best = "https:" + best;

        // Keep clean base URL; ArtworkCache dynamically requests 120px/256px/544px per slot size
        if (best.Contains("googleusercontent.com", StringComparison.OrdinalIgnoreCase))
            best = GoogleThumbSuffixRegex().Replace(best, "=w544-h544-l90-rj");

        return best;
    }

    private static bool TryGetPath(JsonElement root, string p1, string p2, out JsonElement result)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty(p1, out var e1) && e1.ValueKind == JsonValueKind.Object &&
            e1.TryGetProperty(p2, out result))
            return true;

        result = default;
        return false;
    }

    private static bool TryGetPath(JsonElement root, string p1, string p2, string p3, out JsonElement result)
    {
        if (TryGetPath(root, p1, p2, out var e2) && e2.ValueKind == JsonValueKind.Object &&
            e2.TryGetProperty(p3, out result))
            return true;

        result = default;
        return false;
    }

    private static IEnumerable<JsonElement> FindElementsByKey(JsonElement root, string key)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in current.EnumerateObject())
                {
                    if (prop.NameEquals(key))
                        yield return prop.Value;

                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        stack.Push(prop.Value);
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                // Push in reverse so order stays natural left-to-right
                var len = current.GetArrayLength();
                for (int i = len - 1; i >= 0; i--)
                {
                    var item = current[i];
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        stack.Push(item);
                }
            }
        }
    }

    private static IEnumerable<JsonElement> FindPanelRenderersWithoutCounterparts(JsonElement root)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in current.EnumerateObject())
                {
                    if (prop.NameEquals("counterpart"))
                        continue;

                    if (prop.NameEquals("playlistPanelVideoRenderer"))
                        yield return prop.Value;

                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        stack.Push(prop.Value);
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                var len = current.GetArrayLength();
                for (int i = len - 1; i >= 0; i--)
                {
                    var item = current[i];
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        stack.Push(item);
                }
            }
        }
    }

    private static JsonElement? FindFirstElementByKey(JsonElement root, string key)
    {
        foreach (var el in FindElementsByKey(root, key))
            return el;
        return null;
    }

    private static string? FindFirstStringByKey(JsonElement root, string key)
    {
        foreach (var el in FindElementsByKey(root, key))
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    return s;
            }
        }
        return null;
    }

    private static string NormalizeTrackKey(string title, string artist)
    {
        var cleanTitle = NoiseTitleSuffixRegex().Replace(title, string.Empty).Trim();
        return $"{cleanTitle}|{artist}".ToLowerInvariant();
    }

    private static TimeSpan ParseDuration(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return TimeSpan.Zero; // unknown

        var parts = raw.Trim().Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s))
            return new TimeSpan(0, m, s);

        if (parts.Length == 3 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m2) && int.TryParse(parts[2], out var s2))
            return new TimeSpan(h, m2, s2);

        return TimeSpan.Zero;
    }

    private static bool IsNoiseMetadata(string value)
    {
        var v = value.Trim();
        if (v.Contains(':')) return true;
        return v.Contains("tocou", StringComparison.OrdinalIgnoreCase) ||
               v.Contains("vezes", StringComparison.OrdinalIgnoreCase) ||
               v.Contains("plays", StringComparison.OrdinalIgnoreCase) ||
               v.Contains("views", StringComparison.OrdinalIgnoreCase) ||
               v.Contains("visualiza", StringComparison.OrdinalIgnoreCase) ||
               v.Equals("música", StringComparison.OrdinalIgnoreCase) ||
               v.Equals("song", StringComparison.OrdinalIgnoreCase) ||
               v.Equals("vídeo", StringComparison.OrdinalIgnoreCase);
    }

    private static string MakeMonogram(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
            return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";
        return title.Length >= 2 ? title[..2].ToUpperInvariant() : title.ToUpperInvariant();
    }

    [GeneratedRegex(@"=w\d+-h\d+[^&\s]*$", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleThumbSuffixRegex();

    [GeneratedRegex(@"\s*[\(\[](?:visualizer|official.*|audio|lyric.*|music video)[\)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoiseTitleSuffixRegex();

    public void Dispose() => _http.Dispose();
}

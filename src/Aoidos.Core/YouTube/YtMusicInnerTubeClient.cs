using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Core.YouTube;

public sealed record AccountConnectResult(bool Success, string? AccountName, string? ErrorMessage);

/// <summary>
/// Real native YouTube Music InnerTube API client (zero Chromium/WebView).
/// Uses WEB_REMIX JSON endpoints + local SAPISIDHASH cookie authentication.
/// </summary>
public sealed class YtMusicInnerTubeClient : IYtMusicClient, IDisposable
{
    private const string Origin = "https://music.youtube.com";
    private const string ClientVersion = "1.20250201.01.00";

    private static readonly string[] PaletteStarts =
        ["#2B323D", "#22332F", "#382C22", "#262E3E", "#332833", "#2A3538"];
    private static readonly string[] PaletteEnds =
        ["#101318", "#0E1414", "#141110", "#0F1218", "#141016", "#0F1416"];
    private static readonly string[] PaletteAccents =
        ["#D4A574", "#7FA89B", "#8FA4BC", "#C79B7A", "#93A89E", "#A49BBF"];

    private readonly HttpClient _http;
    private readonly LocalSessionStore? _sessionStore;
    private YouTubeAuthSession? _session;
    private List<Track> _cachedTracks = [];
    private IReadOnlyList<Track>? _cachedHistory;
    private IReadOnlyList<Playlist>? _cachedUserPlaylists;

    public YtMusicInnerTubeClient(YouTubeAuthSession? session = null, LocalSessionStore? sessionStore = null)
    {
        _session = session;
        _sessionStore = sessionStore;
        var handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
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
            var menuJson = await PostInnerTubeAsync("/youtubei/v1/account/account_menu", new JsonObject(), ct);
            var accountName = ExtractAccountName(menuJson);
            var isLoggedIn = IsResponseLoggedIn(menuJson);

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
            return new AccountConnectResult(false, null, $"Erro ao conectar: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        var json = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_home"
        }, ct);

        var quickPicks = new List<Track>();
        var playlists = new List<Playlist>();
        var mixes = new List<Playlist>();

        if (json is not null)
        {
            var shelves = FindNodesByKey(json, "musicCarouselShelfRenderer");
            foreach (var shelf in shelves)
            {
                var headerTitle = ExtractText(shelf?["header"]?["musicCarouselShelfBasicHeaderRenderer"]?["title"]) ?? string.Empty;
                var contents = shelf?["contents"]?.AsArray();
                if (contents is null)
                    continue;

                foreach (var item in contents)
                {
                    if (item?["musicResponsiveListItemRenderer"] is JsonObject trackObj)
                    {
                        var track = ParseTrackFromResponsiveItem(trackObj);
                        if (track is not null && quickPicks.All(t => t.Id != track.Id))
                            quickPicks.Add(track);
                    }
                    else if (item?["musicTwoRowItemRenderer"] is JsonObject cardObj)
                    {
                        var pl = ParsePlaylistFromTwoRowItem(cardObj, headerTitle);
                        if (pl is null)
                            continue;

                        var isMix = headerTitle.Contains("mix", StringComparison.OrdinalIgnoreCase) ||
                                    pl.Title.Contains("mix", StringComparison.OrdinalIgnoreCase);

                        if (isMix)
                        {
                            if (mixes.All(p => p.Id != pl.Id)) mixes.Add(pl);
                        }
                        else
                        {
                            if (playlists.All(p => p.Id != pl.Id)) playlists.Add(pl);
                        }
                    }
                }
            }
        }

        if (quickPicks.Count > 0)
            _cachedTracks = quickPicks;

        var likedOrTop = await GetMostPlayedAsync(ct);

        var sections = new List<HomeSection>
        {
            new()
            {
                Id = "yt-quick-picks",
                Title = "Ouvir novamente",
                Subtitle = "Direto do seu feed do YouTube Music",
                Layout = HomeSectionLayout.QuickPicksGrid,
                Tracks = quickPicks.Take(8).ToList()
            },
            new()
            {
                Id = "yt-recommended",
                Title = "Playlists recomendadas",
                Subtitle = "Recomendações personalizadas da sua conta",
                Layout = HomeSectionLayout.PlaylistCarousel,
                Playlists = playlists.Take(10).ToList()
            },
            new()
            {
                Id = "yt-most-played",
                Title = "Mais ouvidas",
                Subtitle = "Histórico recente e favoritas",
                Layout = HomeSectionLayout.RankedTrackList,
                Tracks = likedOrTop.Take(6).ToList()
            },
            new()
            {
                Id = "yt-mixes",
                Title = "Mixes para você",
                Subtitle = "Mixes gerados pelo YouTube Music",
                Layout = HomeSectionLayout.PersonalMixes,
                Playlists = (mixes.Count > 0 ? mixes : playlists.Skip(5)).Take(8).ToList()
            }
        };

        return sections;
    }

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        if (_cachedUserPlaylists is not null)
            return _cachedUserPlaylists;

        var json = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_liked_playlists"
        }, ct);

        var result = new List<Playlist>();
        if (json is not null)
        {
            var cards = FindNodesByKey(json, "musicTwoRowItemRenderer");
            foreach (var card in cards)
            {
                if (card is not JsonObject cardObj)
                    continue;

                var pl = ParsePlaylistFromTwoRowItem(cardObj, "Sua biblioteca");
                if (pl is not null && result.All(x => x.Id != pl.Id))
                    result.Add(pl);
            }
        }

        // Ensure Liked Music shortcut is pinned at top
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

        var json = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = browseId
        }, ct);

        if (json is null)
            return null;

        var title = ExtractText(FindNodesByKey(json, "musicResponsiveHeaderRenderer").FirstOrDefault()?["title"])
                    ?? ExtractText(FindNodesByKey(json, "musicDetailHeaderRenderer").FirstOrDefault()?["title"])
                    ?? (playlistId == "VLLM" ? "Músicas Curtidas" : "Playlist");

        var description = ExtractText(FindNodesByKey(json, "musicResponsiveHeaderRenderer").FirstOrDefault()?["description"]?["musicDescriptionShelfRenderer"]?["description"])
                          ?? "Carregada diretamente do YouTube Music.";

        var thumb = ExtractThumbnailUrl(FindNodesByKey(json, "musicResponsiveHeaderRenderer").FirstOrDefault()?["thumbnail"])
                    ?? ExtractThumbnailUrl(FindNodesByKey(json, "musicDetailHeaderRenderer").FirstOrDefault()?["thumbnail"]);

        var tracks = ExtractTracksFromBrowse(json);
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
        var json = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_liked_videos"
        }, ct);

        var tracks = json is null ? [] : ExtractTracksFromBrowse(json);
        foreach (var t in tracks) t.IsLiked = true;
        return tracks;
    }

    public async Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        if (_cachedHistory is not null)
            return _cachedHistory;

        var json = await PostInnerTubeAsync("/youtubei/v1/browse", new JsonObject
        {
            ["browseId"] = "FEmusic_history"
        }, ct);

        _cachedHistory = json is null ? [] : ExtractTracksFromBrowse(json);
        return _cachedHistory;
    }

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
            return new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>());

        var json = await PostInnerTubeAsync("/youtubei/v1/search", new JsonObject
        {
            ["query"] = q
        }, ct);

        if (json is null)
            return new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>());

        var tracks = ExtractTracksFromBrowse(json);
        var playlists = new List<Playlist>();

        foreach (var item in FindNodesByKey(json, "musicResponsiveListItemRenderer"))
        {
            if (item is not JsonObject obj)
                continue;

            var browseId = obj["navigationEndpoint"]?["browseEndpoint"]?["browseId"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(browseId))
                continue;

            if (browseId.StartsWith("VL", StringComparison.OrdinalIgnoreCase) ||
                browseId.StartsWith("MPRE", StringComparison.OrdinalIgnoreCase))
            {
                var title = ExtractFlexColumnText(obj, 0) ?? "Playlist";
                var subtitle = ExtractFlexColumnText(obj, 1) ?? "YouTube Music";
                var thumb = ExtractThumbnailUrl(obj["thumbnail"]);
                var hash = Math.Abs(browseId.GetHashCode());

                if (playlists.All(p => p.Id != browseId))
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

    public async Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(seedTrack.Id))
            return Array.Empty<Track>();

        var json = await PostInnerTubeAsync("/youtubei/v1/next", new JsonObject
        {
            ["videoId"] = seedTrack.Id,
            ["playlistId"] = $"RDAMVM{seedTrack.Id}",
            ["enablePersistentPlaylistPanel"] = true,
            ["isAudioOnly"] = true
        }, ct);

        if (json is null)
            return Array.Empty<Track>();

        var result = new List<Track>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { seedTrack.Id };
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            NormalizeTrackKey(seedTrack.Title, seedTrack.Artist)
        };

        foreach (var node in FindPanelRenderersWithoutCounterparts(json))
        {
            if (node is not JsonObject obj)
                continue;

            var videoId = obj["videoId"]?.GetValue<string>();
            var title = ExtractText(obj["title"]);
            if (string.IsNullOrWhiteSpace(videoId) || string.IsNullOrWhiteSpace(title))
                continue;

            if (!seenIds.Add(videoId))
                continue;

            var byline = ExtractText(obj["shortBylineText"]) ?? ExtractText(obj["longBylineText"]) ?? "YouTube Music";
            var bylineParts = byline.Split("•", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var artist = bylineParts.Length > 0 ? bylineParts[0] : "YouTube Music";
            var album = bylineParts.Skip(1).FirstOrDefault(p => !IsNoiseMetadata(p)) ?? "Rádio";

            // Skip alternate visualizer/video duplicates of the same song
            var dedupeKey = NormalizeTrackKey(title, artist);
            if (!seenKeys.Add(dedupeKey))
                continue;

            var dur = ParseDuration(ExtractText(obj["lengthText"]));
            var thumb = ExtractThumbnailUrl(obj["thumbnail"]);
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

            if (result.Count >= 22)
                break;
        }

        return result;
    }

    private static IEnumerable<JsonNode?> FindPanelRenderersWithoutCounterparts(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var kv in obj)
            {
                // Skip counterpart music-video/visualizer duplicates inside playlistPanelVideoWrapperRenderer
                if (kv.Key == "counterpart")
                    continue;

                if (kv.Key == "playlistPanelVideoRenderer")
                    yield return kv.Value;

                foreach (var child in FindPanelRenderersWithoutCounterparts(kv.Value))
                    yield return child;
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                foreach (var child in FindPanelRenderersWithoutCounterparts(item))
                    yield return child;
            }
        }
    }

    private static string NormalizeTrackKey(string title, string artist)
    {
        var cleanTitle = System.Text.RegularExpressions.Regex
            .Replace(title, @"\s*[\(\[](?:visualizer|official.*|audio|lyric.*|music video)[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Trim();
        return $"{cleanTitle}|{artist}".ToLowerInvariant();
    }

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default)
    {
        // Phase 2.5 wires /youtubei/v1/like/like; update local UI state cleanly for now.
        var existing = _cachedTracks.FirstOrDefault(t => t.Id == trackId);
        if (existing is not null)
        {
            existing.IsLiked = !existing.IsLiked;
            return Task.FromResult(existing.IsLiked);
        }

        return Task.FromResult(true);
    }

    private async Task<JsonNode?> PostInnerTubeAsync(string endpoint, JsonObject body, CancellationToken ct)
    {
        if (_session is null || !_session.IsValid)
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

        var ua = string.IsNullOrWhiteSpace(_session.UserAgent)
            ? YouTubeAuthSession.DefaultUserAgent
            : _session.UserAgent;

        request.Headers.TryAddWithoutValidation("User-Agent", ua);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("Referer", Origin + "/");
        request.Headers.TryAddWithoutValidation("X-Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "67");
        request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", ClientVersion);
        request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", _session.AuthUserIndex ?? "0");
        request.Headers.TryAddWithoutValidation("Cookie", _session.CookieHeader);

        var auth = _session.BuildAuthorizationHeader(Origin);
        if (!string.IsNullOrEmpty(auth))
            request.Headers.TryAddWithoutValidation("Authorization", auth);

        using var response = await _http.SendAsync(request, ct);
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies) && _session.MergeSetCookies(setCookies))
        {
            _sessionStore?.Save(_session);
        }

        if (!response.IsSuccessStatusCode)
            return null;

        var raw = await response.Content.ReadAsStringAsync(ct);
        return JsonNode.Parse(raw);
    }

    private List<Track> ExtractTracksFromBrowse(JsonNode root)
    {
        var tracks = new List<Track>();
        foreach (var node in FindNodesByKey(root, "musicResponsiveListItemRenderer"))
        {
            if (node is not JsonObject obj)
                continue;

            var track = ParseTrackFromResponsiveItem(obj);
            if (track is not null && tracks.All(t => t.Id != track.Id))
                tracks.Add(track);
        }

        return tracks;
    }

    private Track? ParseTrackFromResponsiveItem(JsonObject obj)
    {
        var videoId = obj["playlistItemData"]?["videoId"]?.GetValue<string>()
                      ?? FindFirstStringByKey(obj, "videoId");

        if (string.IsNullOrWhiteSpace(videoId))
            return null;

        var title = ExtractFlexColumnText(obj, 0);
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var metaRaw = ExtractFlexColumnText(obj, 1) ?? "YouTube Music";
        var parts = metaRaw.Split("•", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var artist = parts.Length > 0 ? parts[0] : "YouTube Music";

        // Filter out view/play counters ("Tocou 29 mi vezes", "12M plays", durations) from album name
        var candidateAlbum = parts.Skip(1).FirstOrDefault(p => !IsNoiseMetadata(p))
                             ?? ExtractFlexColumnText(obj, 2);
        var album = !string.IsNullOrWhiteSpace(candidateAlbum) && !IsNoiseMetadata(candidateAlbum)
            ? candidateAlbum
            : "Single";

        var durationText = ExtractFixedColumnText(obj, 0)
                           ?? parts.FirstOrDefault(p => p.Contains(':'));
        var duration = ParseDuration(durationText);

        var thumb = ExtractThumbnailUrl(obj["thumbnail"]);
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

    private Playlist? ParsePlaylistFromTwoRowItem(JsonObject obj, string category)
    {
        var browseId = obj["navigationEndpoint"]?["browseEndpoint"]?["browseId"]?.GetValue<string>();
        var title = ExtractText(obj["title"]);
        if (string.IsNullOrWhiteSpace(browseId) || string.IsNullOrWhiteSpace(title))
            return null;

        // Skip non-playlist artist/watch items if browseId is a channel UC...
        if (browseId.StartsWith("UC", StringComparison.OrdinalIgnoreCase))
            return null;

        var subtitle = ExtractText(obj["subtitle"]) ?? "YouTube Music";
        var thumb = ExtractThumbnailUrl(obj["thumbnailRenderer"]);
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

    private static bool IsResponseLoggedIn(JsonNode? root)
    {
        if (root is null) return false;
        if (FindNodesByKey(root, "activeAccountHeaderRenderer").Any())
            return true;

        var raw = root.ToJsonString();
        return raw.Contains("\"logged_in\",\"value\":\"1\"", StringComparison.Ordinal);
    }

    private static string? ExtractAccountName(JsonNode? root)
    {
        if (root is null) return null;
        var header = FindNodesByKey(root, "activeAccountHeaderRenderer").FirstOrDefault();
        return ExtractText(header?["accountName"]);
    }

    private static string? ExtractFlexColumnText(JsonObject item, int index)
    {
        var cols = item["flexColumns"]?.AsArray();
        if (cols is null || index >= cols.Count)
            return null;

        return ExtractText(cols[index]?["musicResponsiveListItemFlexColumnRenderer"]?["text"]);
    }

    private static string? ExtractFixedColumnText(JsonObject item, int index)
    {
        var cols = item["fixedColumns"]?.AsArray();
        if (cols is null || index >= cols.Count)
            return null;

        return ExtractText(cols[index]?["musicResponsiveListItemFixedColumnRenderer"]?["text"]);
    }

    private static string? ExtractText(JsonNode? node)
    {
        if (node is null) return null;
        if (node["simpleText"] is JsonValue sv)
            return sv.GetValue<string>();

        if (node["runs"] is JsonArray runs)
        {
            var sb = new StringBuilder();
            foreach (var r in runs)
            {
                var t = r?["text"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(t))
                    sb.Append(t);
            }
            var str = sb.ToString().Trim();
            return str.Length > 0 ? str : null;
        }

        return null;
    }

    private static string? ExtractThumbnailUrl(JsonNode? node)
    {
        if (node is null) return null;
        var thumbs = FindNodesByKey(node, "thumbnails").FirstOrDefault()?.AsArray();
        if (thumbs is null || thumbs.Count == 0)
            return null;

        var best = thumbs.LastOrDefault()?["url"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(best))
            return null;

        if (best.StartsWith("//"))
            best = "https:" + best;

        // Upgrade tiny Googleusercontent thumbnails (=w120-h120-l90-rj) to crisp native 544x544 HD artwork
        if (best.Contains("googleusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            best = System.Text.RegularExpressions.Regex.Replace(
                best,
                @"=w\d+-h\d+[^&\s]*$",
                "=w544-h544-l90-rj");
        }

        return best;
    }

    private static IEnumerable<JsonNode?> FindNodesByKey(JsonNode? node, string key)
    {
        if (node is JsonObject obj)
        {
            foreach (var kv in obj)
            {
                if (kv.Key == key)
                    yield return kv.Value;

                foreach (var child in FindNodesByKey(kv.Value, key))
                    yield return child;
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                foreach (var child in FindNodesByKey(item, key))
                    yield return child;
            }
        }
    }

    private static string? FindFirstStringByKey(JsonNode? node, string key)
    {
        foreach (var match in FindNodesByKey(node, key))
        {
            if (match is JsonValue val && val.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        return null;
    }

    private static TimeSpan ParseDuration(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return TimeSpan.FromSeconds(210);

        var parts = raw.Trim().Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s))
            return new TimeSpan(0, m, s);

        if (parts.Length == 3 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m2) && int.TryParse(parts[2], out var s2))
            return new TimeSpan(h, m2, s2);

        return TimeSpan.FromSeconds(210);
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

    public void Dispose() => _http.Dispose();
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aoidos.Core.Models;
using Aoidos.Core.Services;
using Aoidos.Core.Providers;

namespace Aoidos.Core.Spotify;

public sealed record SpotifyConnectResult(bool Success, string? DisplayName, string? ErrorMessage);

/// <summary>
/// Native 1-click Spotify metadata & library provider (zero Chromium/WebView in Desktop).
/// Uses Spotify's first-party Pathfinder v2 GraphQL API (api-partner.spotify.com/pathfinder/v2/query)
/// with live-captured persisted query hashes + client-token (zero 429 rate-limits, zero Client ID),
/// plus zero-login public playlist/album import via Spotify Embed metadata.
/// <see cref="SyncAsync"/> copies the library to this PC and everything else reads that copy, so nothing here depends
/// on the sign-in still being valid. While it is, about an hour, <see cref="RefreshAsync"/> keeps the copy up to date.
/// </summary>
public sealed partial class SpotifyMusicProvider : IMusicSourceProvider, IDisposable
{
    public const string RedirectUri = "http://127.0.0.1:43819/callback";

    private const string PathfinderUrl = "https://api-partner.spotify.com/pathfinder/v2/query";
    private const string FallbackLibraryHash = "83c39c86ce0bd2f045ba068154ef1bf7a75483951fa1c7f1bf28a77b9540f38c";
    private const string FallbackFetchPlaylistHash = "5c94045b048151be305a86df3e5c339309cbe07082e2f7975dbf14b055b06e6b";
    private const string FallbackLikedTracksHash = "087278b20b743578a6262c2b0b4bcd20d879c503cc359a2285baf083ef944240";
    private const string FallbackHomeHash = "b15801631eddd11480e2ffff75f2e7e68678c3f2fa4e9893829ee6b7dff1ff0b";

    private const string PlaylistIdPrefix = "sp:pl:";

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan LastRefreshBeforeExpiry = TimeSpan.FromMinutes(12);
    private const int MaxFailedRefreshes = 3;

    private static readonly string[] PaletteStarts = ["#1E362A", "#22332F", "#1E2E2B", "#26362E", "#21312A"];
    private static readonly string[] PaletteEnds = ["#0E1411", "#0E1414", "#0D1312", "#0F1512", "#0E1311"];
    private static readonly string[] PaletteAccents = ["#6BBF8E", "#7FA89B", "#88C9A1", "#78B898", "#6EB88D"];

    private readonly LocalSpotifySessionStore _sessionStore = new();
    private readonly HttpClient _http;
    private readonly SpotifyLibraryStore _library = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private CancellationTokenSource _connection = new();

    private SpotifyAuthSession? _session;
    private int _failedRefreshes;
    private IReadOnlyList<Playlist>? _cachedPlaylists;
    private IReadOnlyList<Track>? _cachedTopTracks;
    private IReadOnlyList<Track>? _cachedHistory;
    private IReadOnlyList<Track>? _cachedLiked;

    public SpotifyMusicProvider()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 4,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(16)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

        _session = _sessionStore.Load();
        if (_session is not null)
            LastSyncedAt = _library.LoadInfo()?.SyncedAt;
    }

    public string ProviderId => "spotify";
    public string DisplayName => "Spotify";
    public string Subtitle => IsConnected ? $"Conectado · {AccountDisplayName}" : "Playlists, curtidas e recomendações do Spotify";
    public bool RequiresAccount => true;
    public bool IsReady => IsConnected;

    public bool IsConnected => _session is { HasTokens: true };
    public string AccountDisplayName => string.IsNullOrWhiteSpace(_session?.DisplayName) ? "Spotify" : _session!.DisplayName!;
    public string? SavedClientId => _session?.ClientId;

    /// <summary>When the lists on this PC were read from Spotify, or null if that never happened.</summary>
    public DateTimeOffset? LastSyncedAt { get; private set; }

    /// <summary>Picks up what the sign-in window just saved.</summary>
    public SpotifyConnectResult ReloadSavedSession()
    {
        var loaded = _sessionStore.Load();
        if (loaded is not { IsExpired: false })
            return new SpotifyConnectResult(false, null, "Não foi possível validar a sessão do Spotify.");

        _session = loaded;
        _failedRefreshes = 0;
        return new SpotifyConnectResult(true, AccountDisplayName, null);
    }

    /// <summary>
    /// True when the last sign-in is still good and there is something left to read from it: a sync that was interrupted,
    /// or an account connected by a version of the app that did not keep the lists.
    /// </summary>
    public bool CanResumeSync => _session is { IsExpired: false } && _library.LoadInfo() is not { HasAllPlaylists: true };

    /// <summary>
    /// True when the copy on this PC is getting old, or the sign-in is about to expire and this is the last chance to read
    /// what changed. False once it has expired, or when Spotify keeps refusing: only the sign-in window solves either.
    /// </summary>
    public bool IsRefreshDue(DateTimeOffset now)
    {
        if (_session is not { IsWebSession: true } session || LastSyncedAt is not { } syncedAt || _failedRefreshes >= MaxFailedRefreshes)
            return false;

        var remaining = session.ExpiresAtUtc.AddMinutes(-2) - now;
        var age = now - syncedAt;
        return remaining > TimeSpan.Zero &&
            (age >= RefreshInterval || (remaining <= LastRefreshBeforeExpiry && age >= LastRefreshBeforeExpiry));
    }

    /// <summary>The same as <see cref="SyncAsync"/>, but not asked for by the user, so it gives up if Spotify keeps refusing.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        var isDone = await SyncAsync(ct).ConfigureAwait(false);
        _failedRefreshes = isDone ? 0 : _failedRefreshes + 1;
        return isDone;
    }

    /// <summary>Copies playlists, liked songs and recommendations to this PC. Returns false, keeping the previous copy, if Spotify did not answer.</summary>
    public async Task<bool> SyncAsync(CancellationToken ct = default)
    {
        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _connection.Token);
            var token = linked.Token;

            var playlistsTask = FetchUserPlaylistsAsync(token);
            var likedTask = FetchLikedTracksAsync(token);
            var homeTask = FetchHomeRecommendationsAsync(token);
            await Task.WhenAll(playlistsTask, likedTask, homeTask).ConfigureAwait(false);

            if (playlistsTask.Result is not { } playlists)
                return false;

            _library.SavePlaylists(playlists, token);
            if (likedTask.Result is { } liked)
                _library.SaveLiked(liked, token);
            if (homeTask.Result is { } home)
                _library.SaveHome(home, token);

            var info = new SpotifySyncInfo(DateTimeOffset.UtcNow, HasAllPlaylists: false);
            _library.SaveInfo(info, token);
            LastSyncedAt = info.SyncedAt;
            ClearCaches();
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>
    /// Copies the songs of every playlist, which takes longer than the lists themselves. Meant to follow <see cref="SyncAsync"/>
    /// while the app is already in use. Reports how many of them are done.
    /// </summary>
    public async Task SyncPlaylistTracksAsync(IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        const int parallelRequests = 3;
        const int maxFailures = 5; // Spotify is refusing: insisting would not help

        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _connection.Token);
            if (_library.LoadInfo() is not { } info)
                return;

            // The user's own playlists first, then the ones Spotify recommends
            var recommended = (_library.LoadHome()?.Sections ?? []).SelectMany(s => s.Cards).Select(c => c.Playlist);
            var ids = (_library.LoadPlaylists() ?? []).Concat(recommended)
                .Where(p => p is { IsLikedCollection: false } && p.Id.StartsWith(PlaylistIdPrefix, StringComparison.OrdinalIgnoreCase))
                .Select(p => p!.Id[PlaylistIdPrefix.Length..])
                .Distinct(StringComparer.Ordinal)
                .ToList();

            int done = 0, failures = 0;
            progress?.Report((0, ids.Count));
            await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = parallelRequests, CancellationToken = linked.Token }, async (id, token) =>
            {
                if (Volatile.Read(ref failures) >= maxFailures)
                    return;

                Playlist? playlist = null;
                try
                {
                    playlist = await FetchPathfinderPlaylistAsync(id, token).ConfigureAwait(false);
                }
                catch (Exception) when (!token.IsCancellationRequested) { }

                if (playlist is not null)
                    _library.SavePlaylist(id, playlist, token);
                else
                    Interlocked.Increment(ref failures);
                progress?.Report((Interlocked.Increment(ref done), ids.Count));
            }).ConfigureAwait(false);

            if (failures >= maxFailures)
                return;

            _library.KeepOnly(ids, linked.Token);
            _library.SaveInfo(info with { HasAllPlaylists = true }, linked.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Offline or disconnected halfway: the playlists already copied stay, and the others are read when opened
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public void Disconnect()
    {
        _connection.Cancel();
        _connection = new CancellationTokenSource();
        _session = null;
        _sessionStore.Clear();
        _library.Clear();
        LastSyncedAt = null;
        ClearCaches();
    }

    private void ClearCaches()
    {
        _cachedPlaylists = null;
        _cachedTopTracks = null;
        _cachedHistory = null;
        _cachedLiked = null;
    }

    public async Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        if (!IsConnected)
            return Array.Empty<HomeSection>();

        var userPlaylists = await GetUserPlaylistsAsync(ct).ConfigureAwait(false);
        var (homeSections, homeTracks) = _library.LoadHome() ?? new SpotifyHome([], []);

        // Ensure we always have rich Spotify tracks for QuickPicks & MostPlayed in the Unified Hub
        var quickTracks = new List<Track>(homeTracks);
        if (quickTracks.Count < 6)
        {
            var liked = await GetLikedTracksAsync(ct).ConfigureAwait(false);
            foreach (var t in liked)
            {
                if (quickTracks.All(x => x.Id != t.Id))
                    quickTracks.Add(t);
                if (quickTracks.Count >= 12)
                    break;
            }
        }

        // If still empty (e.g. brand new liked list), sample top tracks from user's first Spotify playlist!
        if (quickTracks.Count < 4)
        {
            var firstPl = userPlaylists.FirstOrDefault(p => !p.IsLikedCollection && p.Id.StartsWith(PlaylistIdPrefix, StringComparison.OrdinalIgnoreCase));
            if (firstPl is not null)
            {
                var fullPl = await GetPlaylistByIdAsync(firstPl.Id, ct).ConfigureAwait(false);
                if (fullPl is not null)
                {
                    foreach (var t in fullPl.Tracks.Take(10))
                    {
                        if (quickTracks.All(x => x.Id != t.Id))
                            quickTracks.Add(t);
                    }
                }
            }
        }

        _cachedHistory = quickTracks.Take(20).ToList();
        _cachedTopTracks = quickTracks.Skip(4).Concat(quickTracks.Take(4)).Take(20).ToList();

        var sections = new List<HomeSection>(homeSections.Count + 3)
        {
            new()
            {
                Id = "sp-recent",
                Title = "Ouvir novamente",
                Subtitle = "Direto do seu Spotify",
                Layout = HomeSectionLayout.QuickPicksGrid,
                SourceId = "spotify",
                Tracks = quickTracks.Take(12).ToList()
            }
        };

        sections.AddRange(homeSections);
        sections.Add(new HomeSection
        {
            Id = "sp-playlists",
            Title = "Suas playlists do Spotify",
            Subtitle = "Spotify",
            Layout = HomeSectionLayout.PlaylistCarousel,
            SourceId = "spotify",
            Playlists = userPlaylists.Where(p => !p.IsLikedCollection).Take(20).ToList()
        });
        sections.Add(new HomeSection
        {
            Id = "sp-top",
            Title = "Mais ouvidas",
            Subtitle = "Destaques da sua biblioteca no Spotify",
            Layout = HomeSectionLayout.RankedTrackList,
            SourceId = "spotify",
            Tracks = _cachedTopTracks.Take(8).ToList()
        });

        return sections.Where(s => s.HasContent).ToList();
    }

    public Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return Task.FromResult<IReadOnlyList<Playlist>>([]);

        _cachedPlaylists ??= _library.LoadPlaylists();
        return Task.FromResult(_cachedPlaylists ?? []);
    }

    private async Task<IReadOnlyList<Playlist>?> FetchUserPlaylistsAsync(CancellationToken ct)
    {
        const int pageSize = 50;
        const int maxPlaylists = 500;

        var list = new List<Playlist> { CreateLikedCollectionPlaylist() };
        int totalCount = int.MaxValue;

        for (int offset = 0; offset < Math.Min(totalCount, maxPlaylists); offset += pageSize)
        {
            var varsJson = $$"""{"filters":[],"order":null,"textFilter":"","features":["LIKED_SONGS","YOUR_EPISODES_V2","PRERELEASES","EVENTS"],"limit":{{pageSize}},"offset":{{offset}},"flatten":false,"expandedFolders":[],"folderUri":null,"includeFoldersWhenFlattening":true}""";

            var doc = await PostPathfinderAsync("libraryV3", varsJson, FallbackLibraryHash, ct).ConfigureAwait(false);
            if (doc is null ||
                !TryGetPath(doc.RootElement, "data", "me", "libraryV3", out var libPage) ||
                !libPage.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            totalCount = libPage.TryGetProperty("totalCount", out var total) && total.ValueKind == JsonValueKind.Number ? total.GetInt32() : 0;
            foreach (var entry in items.EnumerateArray())
            {
                if (!entry.TryGetProperty("item", out var itemObj) || itemObj.ValueKind != JsonValueKind.Object ||
                    !itemObj.TryGetProperty("__typename", out var typeName) || typeName.GetString() != "PlaylistResponseWrapper")
                {
                    continue;
                }

                var pl = ParsePathfinderPlaylistWrapper(itemObj);
                if (pl is not null && list.All(x => !x.Id.Equals(pl.Id, StringComparison.OrdinalIgnoreCase)))
                    list.Add(pl);
            }
        }

        return list;
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
        if (playlistId.Equals("sp:liked", StringComparison.OrdinalIgnoreCase))
        {
            var liked = await GetLikedTracksAsync(ct).ConfigureAwait(false);
            return new Playlist
            {
                Id = "sp:liked",
                Title = "Curtidas · Spotify",
                Subtitle = liked.Count > 0 ? $"Spotify · {liked.Count} faixas" : "Spotify",
                Description = "Faixas salvas na sua conta do Spotify.",
                Category = "Spotify",
                SourceId = "spotify",
                Tracks = liked,
                IsLikedCollection = true,
                AccentHex = "#6BBF8E",
                CoverStartHex = "#1E362A",
                CoverEndHex = "#0E1411",
                Monogram = "★"
            };
        }

        var isAlbum = playlistId.StartsWith("sp:alb:", StringComparison.OrdinalIgnoreCase);
        var rawId = playlistId.StartsWith(PlaylistIdPrefix, StringComparison.OrdinalIgnoreCase)
            ? playlistId[PlaylistIdPrefix.Length..]
            : (isAlbum ? playlistId[7..] : playlistId);

        if (IsConnected && !isAlbum)
        {
            if (_library.LoadPlaylist(rawId) is { } saved)
                return saved;

            if (await FetchPathfinderPlaylistAsync(rawId, ct).ConfigureAwait(false) is { } live)
                return live;
        }

        return await FetchPublicEmbedAsync(isAlbum ? "album" : "playlist", rawId, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return Array.Empty<Track>();

        if (_cachedTopTracks is { Count: > 0 })
            return _cachedTopTracks;

        await GetHomeFeedAsync(null, ct).ConfigureAwait(false);
        return _cachedTopTracks ?? Array.Empty<Track>();
    }

    public Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return Task.FromResult<IReadOnlyList<Track>>([]);

        _cachedLiked ??= _library.LoadLiked();
        return Task.FromResult(_cachedLiked ?? []);
    }

    private async Task<IReadOnlyList<Track>?> FetchLikedTracksAsync(CancellationToken ct)
    {
        const int pageSize = 50;
        const int maxTracks = 2000;

        var list = new List<Track>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int totalCount = int.MaxValue;

        for (int offset = 0; offset < Math.Min(totalCount, maxTracks); offset += pageSize)
        {
            var varsJson = JsonSerializer.Serialize(new { offset, limit = pageSize });
            var doc = await PostPathfinderAsync("fetchLibraryTracks", varsJson, FallbackLikedTracksHash, ct).ConfigureAwait(false);
            if (doc is null ||
                !TryGetPath(doc.RootElement, "data", "me", "library", out var library) ||
                !library.TryGetProperty("tracks", out var page) ||
                !page.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            if (page.TryGetProperty("totalCount", out var total) && total.ValueKind == JsonValueKind.Number)
                totalCount = total.GetInt32();
            if (items.GetArrayLength() == 0)
                break;

            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("track", out var wrapper) || !wrapper.TryGetProperty("data", out var data))
                    continue;

                // Here the track address sits next to the track data instead of inside it
                var uri = wrapper.TryGetProperty("_uri", out var uriEl) && uriEl.ValueKind == JsonValueKind.String
                    ? uriEl.GetString()
                    : null;
                var track = ParsePathfinderTrackObject(data, "Músicas Curtidas", uri);
                if (track is null || !seen.Add(track.Id))
                    continue;

                track.IsLiked = true;
                list.Add(track);
            }
        }

        return list;
    }

    public async Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return Array.Empty<Track>();

        if (_cachedHistory is { Count: > 0 })
            return _cachedHistory;

        await GetHomeFeedAsync(null, ct).ConfigureAwait(false);
        return _cachedHistory ?? Array.Empty<Track>();
    }

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(query))
            return new SearchResult(query, null, Array.Empty<Track>(), Array.Empty<Playlist>());

        var q = query.Trim();

        // Filter local Spotify cache instantaneously (zero 429 risk)
        var pls = await GetUserPlaylistsAsync(ct).ConfigureAwait(false);
        var matchedPlaylists = pls
            .Where(p => p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        p.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToList();

        var trackPool = (await GetLikedTracksAsync(ct).ConfigureAwait(false))
            .Concat(_cachedHistory ?? Array.Empty<Track>())
            .Concat(_cachedTopTracks ?? Array.Empty<Track>());

        var matchedTracks = trackPool
            .Where(t => t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        t.Album.Contains(q, StringComparison.OrdinalIgnoreCase))
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Take(12)
            .ToList();

        return new SearchResult(q, matchedTracks.FirstOrDefault(), matchedTracks, matchedPlaylists);
    }

    public Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default) =>
        Task.FromResult(true);

    /// <summary>
    /// Imports a Spotify playlist or album from a URL (open.spotify.com/playlist/... or /album/...).
    /// Uses Pathfinder v2 if signed in (supports private & large playlists!), otherwise parses the public embed page!
    /// </summary>
    public async Task<Playlist?> ImportFromUrlAsync(string url, string? customTitle = null, CancellationToken ct = default)
    {
        var match = SpotifyLinkRegex().Match(url);
        if (!match.Success)
            return null;

        var kind = match.Groups[1].Value.ToLowerInvariant();
        var id = match.Groups[2].Value;

        Playlist? imported = null;
        if (IsConnected && kind == "playlist")
            imported = await FetchPathfinderPlaylistAsync(id, ct).ConfigureAwait(false) ?? _library.LoadPlaylist(id);

        imported ??= await FetchPublicEmbedAsync(kind == "album" ? "album" : "playlist", id, ct).ConfigureAwait(false);
        if (imported is null)
            return null;

        var finalTitle = !string.IsNullOrWhiteSpace(customTitle) ? customTitle.Trim() : imported.Title;
        return new Playlist
        {
            Id = $"custom:sp:{id}",
            Title = finalTitle,
            Subtitle = $"Importada do Spotify · {imported.Tracks.Count} faixas",
            Description = imported.Description,
            Category = "Spotify",
            SourceId = "spotify",
            Tracks = imported.Tracks,
            AccentHex = imported.AccentHex,
            CoverStartHex = imported.CoverStartHex,
            CoverEndHex = imported.CoverEndHex,
            Monogram = MakeMonogram(finalTitle),
            ArtworkUrl = imported.ArtworkUrl
        };
    }

    private async Task<SpotifyHome?> FetchHomeRecommendationsAsync(CancellationToken ct)
    {
        // Use exact captured variables for `home` (includes homeEndUserIntegration required by Spotify GraphQL)
        if (_session is null || !_session.OperationVariables.TryGetValue("home", out var homeVars) || string.IsNullOrWhiteSpace(homeVars))
            return null;

        var doc = await PostPathfinderAsync("home", homeVars, FallbackHomeHash, ct).ConfigureAwait(false);
        return doc is null
            ? null
            : new SpotifyHome(ParseHomeSections(doc.RootElement), ExtractPathfinderTracksAnywhere(doc.RootElement, "Spotify"));
    }

    /// <summary>
    /// Keeps Spotify's own home sections and titles. Sections with a single suggestion (Spotify sends about
    /// twenty of them) are grouped into one carousel; artists and podcasts are skipped because the app can't open them.
    /// </summary>
    private static List<HomeSection> ParseHomeSections(JsonElement root)
    {
        const int minCardsPerSection = 3;
        var sections = new List<HomeSection>();
        var usedTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var singles = new List<HomeCard>();

        foreach (var node in WalkObjects(root))
        {
            if (!TryGetPath(node, "sectionItems", "items", out var items) || items.ValueKind != JsonValueKind.Array)
                continue;

            var cards = new List<HomeCard>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object ||
                    !content.TryGetProperty("__typename", out var tnEl) || tnEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var pl = tnEl.GetString() switch
                {
                    "PlaylistResponseWrapper" => ParsePathfinderPlaylistWrapper(content, preferDescription: true),
                    "AlbumResponseWrapper" => ParsePathfinderAlbumWrapper(content),
                    _ => null
                };
                if (pl is not null && cards.All(c => c.Id != pl.Id))
                    cards.Add(new HomeCard(pl, null));
            }

            // Only the shortcuts block at the top of Spotify's home comes without a title
            var title = TryGetPath(node, "data", "title", "transformedLabel", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? tEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(title))
                title = "Atalhos do Spotify";

            if (cards.Count < minCardsPerSection || !usedTitles.Add(title))
            {
                singles.AddRange(cards);
                continue;
            }

            sections.Add(CreateHomeSection($"sp-home:{title.ToLowerInvariant()}", title, cards));
        }

        var shown = sections.SelectMany(s => s.Cards).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extra = singles.Where(c => shown.Add(c.Id)).Take(20).ToList();
        if (extra.Count > 0)
            sections.Insert(Math.Min(2, sections.Count), CreateHomeSection("sp-home-extra", "Mais sugestões para você", extra));

        return sections;
    }

    private static HomeSection CreateHomeSection(string id, string title, List<HomeCard> cards) => new()
    {
        Id = id,
        Title = title,
        Subtitle = "Spotify",
        Layout = HomeSectionLayout.PlaylistCarousel,
        SourceId = "spotify",
        Cards = cards
    };

    private async Task<Playlist?> FetchPathfinderPlaylistAsync(string playlistId, CancellationToken ct)
    {
        const int pageSize = 100;
        const int maxTracks = 2000;

        string name = "Playlist Spotify";
        string? desc = null;
        string? thumb = null;
        int totalCount = int.MaxValue;

        var tracks = new List<Track>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int offset = 0; offset < totalCount && tracks.Count < maxTracks; offset += pageSize)
        {
            var varsJson = JsonSerializer.Serialize(new
            {
                uri = $"spotify:playlist:{playlistId}",
                offset,
                limit = pageSize,
                enableWatchFeedEntrypoint = false
            });

            var doc = await PostPathfinderAsync("fetchPlaylist", varsJson, FallbackFetchPlaylistHash, ct).ConfigureAwait(false);
            if (doc is null || !TryGetPath(doc.RootElement, "data", "playlistV2", out var plObj))
                return null; // half a playlist must not replace a whole one

            if (offset == 0)
            {
                if (plObj.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                    name = nEl.GetString() ?? name;
                if (plObj.TryGetProperty("description", out var dEl) && dEl.ValueKind == JsonValueKind.String)
                    desc = dEl.GetString();
                thumb = ExtractPathfinderImages(plObj);
            }

            if (plObj.TryGetProperty("content", out var contentEl) &&
                contentEl.TryGetProperty("totalCount", out var tcEl) &&
                tcEl.ValueKind == JsonValueKind.Number)
            {
                totalCount = tcEl.GetInt32();
            }

            var pageTracks = ExtractPathfinderTracksAnywhere(plObj, name);
            if (pageTracks.Count == 0)
                break;

            int addedThisPage = 0;
            foreach (var t in pageTracks)
            {
                if (seen.Add(t.Id))
                {
                    tracks.Add(t);
                    addedThisPage++;
                }
            }

            if (pageTracks.Count < pageSize || addedThisPage == 0)
                break;
        }

        if (tracks.Count == 0 && totalCount == int.MaxValue)
            return null;

        var hash = Math.Abs(playlistId.GetHashCode());

        return new Playlist
        {
            Id = $"sp:pl:{playlistId}",
            Title = name,
            Subtitle = $"Spotify · {tracks.Count} faixas",
            Description = string.IsNullOrWhiteSpace(desc) ? "Sincronizada com sua conta do Spotify." : desc,
            Category = "Spotify",
            SourceId = "spotify",
            Tracks = tracks,
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(name),
            ArtworkUrl = thumb
        };
    }

    private async Task<JsonResponse?> PostPathfinderAsync(
        string operationName,
        string variablesJson,
        string? fallbackHash,
        CancellationToken ct)
    {
        // Once it expires, only the user can get a new one, through the sign-in window
        if (_session is not { IsExpired: false } session)
            return null;

        var hash = session.OperationHashes.TryGetValue(operationName, out var captured) && !string.IsNullOrWhiteSpace(captured)
            ? captured
            : fallbackHash;

        if (string.IsNullOrWhiteSpace(hash))
            return null;

        var payload = "{\"variables\":" + variablesJson +
                      ",\"operationName\":\"" + operationName +
                      "\",\"extensions\":{\"persistedQuery\":{\"version\":1,\"sha256Hash\":\"" + hash + "\"}}}";

        using var req = new HttpRequestMessage(HttpMethod.Post, PathfinderUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("Accept-Language", "pt-BR");
        req.Headers.TryAddWithoutValidation("App-Platform", "WebPlayer");
        req.Headers.TryAddWithoutValidation("Origin", "https://open.spotify.com");
        req.Headers.TryAddWithoutValidation("Referer", "https://open.spotify.com/");
        if (!string.IsNullOrWhiteSpace(session.UserAgent))
            req.Headers.TryAddWithoutValidation("User-Agent", session.UserAgent);
        if (!string.IsNullOrWhiteSpace(session.ClientToken))
            req.Headers.TryAddWithoutValidation("client-token", session.ClientToken);

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return null;

        return await JsonResponse.ReadAsync(resp.Content, ct).ConfigureAwait(false);
    }

    private static Playlist CreateLikedCollectionPlaylist() => new()
    {
        Id = "sp:liked",
        Title = "Curtidas · Spotify",
        Subtitle = "Spotify",
        Description = "Faixas salvas na sua biblioteca do Spotify.",
        Category = "Spotify",
        SourceId = "spotify",
        Tracks = Array.Empty<Track>(),
        IsLikedCollection = true,
        AccentHex = "#6BBF8E",
        CoverStartHex = "#1E362A",
        CoverEndHex = "#0E1411",
        Monogram = "★"
    };

    private static Playlist? ParsePathfinderAlbumWrapper(JsonElement wrapper)
    {
        if (!wrapper.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        var uri = data.TryGetProperty("uri", out var uEl) && uEl.ValueKind == JsonValueKind.String ? uEl.GetString() : null;
        var name = data.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
        const string prefix = "spotify:album:";
        if (string.IsNullOrWhiteSpace(name) || uri is null || !uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var artists = new List<string>();
        if (TryGetPath(data, "artists", "items", out var artistItems) && artistItems.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in artistItems.EnumerateArray())
            {
                if (TryGetPath(a, "profile", "name", out var an) && an.GetString() is { Length: > 0 } artist)
                    artists.Add(artist);
            }
        }

        var id = uri[prefix.Length..];
        var hash = Math.Abs(id.GetHashCode());
        var subtitle = artists.Count > 0 ? $"Álbum · {string.Join(", ", artists)}" : "Álbum · Spotify";

        return new Playlist
        {
            Id = $"sp:alb:{id}",
            Title = name.Trim(),
            Subtitle = subtitle,
            Description = subtitle,
            Category = "Spotify",
            SourceId = "spotify",
            Tracks = Array.Empty<Track>(),
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(name),
            ArtworkUrl = TryGetPath(data, "coverArt", "sources", out var sources) && sources.ValueKind == JsonValueKind.Array
                ? PickBestSourceUrl(sources)
                : null
        };
    }

    private static Playlist? ParsePathfinderPlaylistWrapper(JsonElement wrapper, bool preferDescription = false)
    {
        if (!wrapper.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        var uri = (wrapper.TryGetProperty("_uri", out var u1) && u1.ValueKind == JsonValueKind.String ? u1.GetString() : null)
                  ?? (data.TryGetProperty("uri", out var u2) && u2.ValueKind == JsonValueKind.String ? u2.GetString() : null);

        if (string.IsNullOrWhiteSpace(uri) || !uri.StartsWith("spotify:playlist:", StringComparison.OrdinalIgnoreCase))
            return null;

        var id = uri["spotify:playlist:".Length..];
        var name = data.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
            ? nEl.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var owner = TryGetPath(data, "ownerV2", "data", out var ownerData) &&
                    ownerData.TryGetProperty("name", out var oName) && oName.ValueKind == JsonValueKind.String
            ? oName.GetString()
            : null;

        var desc = data.TryGetProperty("description", out var dEl) && dEl.ValueKind == JsonValueKind.String
            ? WebUtility.HtmlDecode(HtmlTagRegex().Replace(dEl.GetString() ?? string.Empty, string.Empty)).Trim()
            : null;

        var thumb = ExtractPathfinderImages(data);
        var hash = Math.Abs(id.GetHashCode());

        return new Playlist
        {
            Id = $"sp:pl:{id}",
            Title = name.Trim(),
            Subtitle = preferDescription && !string.IsNullOrWhiteSpace(desc)
                ? desc
                : (!string.IsNullOrWhiteSpace(owner) ? $"Spotify · {owner}" : "Spotify"),
            Description = string.IsNullOrWhiteSpace(desc) ? "Playlist da sua conta Spotify." : desc,
            Category = "Spotify",
            SourceId = "spotify",
            Tracks = Array.Empty<Track>(),
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(name),
            ArtworkUrl = thumb
        };
    }

    private static List<Track> ExtractPathfinderTracksAnywhere(JsonElement root, string fallbackAlbum)
    {
        var list = new List<Track>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var el in WalkObjects(root))
        {
            if (el.TryGetProperty("__typename", out var tn) &&
                tn.ValueKind == JsonValueKind.String &&
                tn.GetString() == "Track")
            {
                var trk = ParsePathfinderTrackObject(el, fallbackAlbum);
                if (trk is not null && seen.Add(trk.Id))
                    list.Add(trk);
            }
        }

        return list;
    }

    private static Track? ParsePathfinderTrackObject(JsonElement el, string fallbackAlbum, string? knownUri = null)
    {
        var name = el.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
            ? nEl.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var uri = el.TryGetProperty("uri", out var uEl) && uEl.ValueKind == JsonValueKind.String
            ? uEl.GetString()
            : knownUri;
        var spId = !string.IsNullOrWhiteSpace(uri)
            ? uri.Split(':').LastOrDefault()
            : null;
        if (string.IsNullOrWhiteSpace(spId))
            return null;

        var artists = new List<string>();
        if (TryGetPath(el, "artists", "items", out var aItems) && aItems.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in aItems.EnumerateArray())
            {
                if (TryGetPath(a, "profile", "name", out var an) && an.ValueKind == JsonValueKind.String)
                {
                    var s = an.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                        artists.Add(s);
                }
            }
        }

        var album = fallbackAlbum;
        string? art = null;
        if (el.TryGetProperty("albumOfTrack", out var alb) && alb.ValueKind == JsonValueKind.Object)
        {
            if (alb.TryGetProperty("name", out var albName) && albName.ValueKind == JsonValueKind.String)
                album = albName.GetString() ?? album;

            if (TryGetPath(alb, "coverArt", "sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
                art = PickBestSourceUrl(sources);

            if (artists.Count == 0 && TryGetPath(alb, "artists", "items", out var albArtists) && albArtists.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in albArtists.EnumerateArray())
                {
                    if (TryGetPath(a, "profile", "name", out var an) && an.ValueKind == JsonValueKind.String)
                    {
                        var s = an.GetString();
                        if (!string.IsNullOrWhiteSpace(s))
                            artists.Add(s);
                    }
                }
            }
        }

        long durMs = 0; // unknown
        if (TryGetPath(el, "trackDuration", "totalMilliseconds", out var dm1) && dm1.ValueKind == JsonValueKind.Number)
            durMs = dm1.GetInt64();
        else if (TryGetPath(el, "duration", "totalMilliseconds", out var dm2) && dm2.ValueKind == JsonValueKind.Number)
            durMs = dm2.GetInt64();

        var artist = artists.Count > 0 ? string.Join(", ", artists) : "Spotify";
        var hash = Math.Abs(spId.GetHashCode());

        return new Track
        {
            Id = $"sp:{spId}",
            Title = name.Trim(),
            Artist = artist,
            Album = album,
            Duration = TimeSpan.FromMilliseconds(Math.Max(1000, durMs)),
            MoodTag = "Spotify",
            SourceId = "spotify",
            ArtworkUrl = art,
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(name),
            QualityLabel = "Spotify"
        };
    }

    private async Task<Playlist?> FetchPublicEmbedAsync(string kind, string id, CancellationToken ct)
    {
        try
        {
            var embedUrl = $"https://open.spotify.com/embed/{kind}/{id}";
            using var resp = await _http.GetAsync(embedUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var match = NextDataRegex().Match(html);
            if (!match.Success)
                return null;

            using var doc = JsonDocument.Parse(match.Groups[1].Value);
            if (!TryGetPath(doc.RootElement, "props", "pageProps", out var pageProps) ||
                !TryGetPath(pageProps, "state", "data", out var data) ||
                !data.TryGetProperty("entity", out var entity))
            {
                return null;
            }

            var name = entity.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString() ?? "Playlist Spotify"
                : "Playlist Spotify";

            string? coverUrl = null;
            if (TryGetPath(entity, "coverArt", "sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
                coverUrl = PickBestSourceUrl(sources);

            var tracks = new List<Track>();
            if (entity.TryGetProperty("trackList", out var tl) && tl.ValueKind == JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var item in tl.EnumerateArray())
                {
                    var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(title))
                        continue;

                    var subtitle = item.TryGetProperty("subtitle", out var aEl) ? aEl.GetString() : null;
                    var artist = string.IsNullOrWhiteSpace(subtitle) ? "Spotify" : subtitle.Replace('\u00A0', ' ').Trim();
                    var durMs = item.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number
                        ? dEl.GetInt64()
                        : 0L;
                    var uri = item.TryGetProperty("uri", out var uEl) ? uEl.GetString() : null;
                    var spTrackId = uri?.Split(':').LastOrDefault() ?? $"{id}_{idx++}";
                    var hash = Math.Abs(spTrackId.GetHashCode());

                    tracks.Add(new Track
                    {
                        Id = $"sp:{spTrackId}",
                        Title = title.Trim(),
                        Artist = artist,
                        Album = name,
                        Duration = TimeSpan.FromMilliseconds(Math.Max(1000, durMs)),
                        MoodTag = "Spotify",
                        SourceId = "spotify",
                        ArtworkUrl = coverUrl,
                        AccentHex = PaletteAccents[hash % PaletteAccents.Length],
                        CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
                        CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
                        Monogram = MakeMonogram(title),
                        QualityLabel = "Spotify"
                    });
                }
            }

            var plHash = Math.Abs(id.GetHashCode());
            return new Playlist
            {
                Id = $"sp:pl:{id}",
                Title = name,
                Subtitle = $"Spotify · {tracks.Count} faixas",
                Description = $"Importada do Spotify ({tracks.Count} faixas)",
                Category = "Spotify",
                SourceId = "spotify",
                Tracks = tracks,
                AccentHex = PaletteAccents[plHash % PaletteAccents.Length],
                CoverStartHex = PaletteStarts[plHash % PaletteStarts.Length],
                CoverEndHex = PaletteEnds[plHash % PaletteEnds.Length],
                Monogram = MakeMonogram(name),
                ArtworkUrl = coverUrl
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractPathfinderImages(JsonElement obj)
    {
        if (TryGetPath(obj, "images", "items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var img in items.EnumerateArray())
            {
                if (img.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
                {
                    var url = PickBestSourceUrl(sources);
                    if (!string.IsNullOrWhiteSpace(url))
                        return url;
                }
            }
        }
        return null;
    }

    private static string? PickBestSourceUrl(JsonElement sources)
    {
        string? best = null;
        foreach (var s in sources.EnumerateArray())
        {
            if (s.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
            {
                var url = u.GetString();
                if (string.IsNullOrWhiteSpace(url))
                    continue;

                best ??= url;
                if (s.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number && w.GetInt32() is >= 250 and <= 640)
                    return url;
            }
        }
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

    private static IEnumerable<JsonElement> WalkObjects(JsonElement root)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var curr = stack.Pop();
            if (curr.ValueKind == JsonValueKind.Object)
            {
                yield return curr;
                foreach (var prop in curr.EnumerateObject())
                {
                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        stack.Push(prop.Value);
                }
            }
            else if (curr.ValueKind == JsonValueKind.Array)
            {
                var len = curr.GetArrayLength();
                for (int i = len - 1; i >= 0; i--)
                {
                    var item = curr[i];
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        stack.Push(item);
                }
            }
        }
    }

    private static string MakeMonogram(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
            return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";
        return title.Length >= 2 ? title[..2].ToUpperInvariant() : title.ToUpperInvariant();
    }

    public static bool IsSpotifyUrl(string input) =>
        !string.IsNullOrWhiteSpace(input) && SpotifyLinkRegex().IsMatch(input);

    [GeneratedRegex(@"(?:open\.spotify\.com/(?:intl-[a-z-]+/)?|spotify:)(playlist|album|track)[/:]([A-Za-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpotifyLinkRegex();

    [GeneratedRegex(@"<script\s+id=""__NEXT_DATA__""[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NextDataRegex();

    [GeneratedRegex("<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    public void Dispose()
    {
        _http.Dispose();
        _connection.Cancel();
        _syncGate.Dispose();
    }
}

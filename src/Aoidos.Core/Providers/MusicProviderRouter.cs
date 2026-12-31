using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Services;
using Aoidos.Core.Spotify;
using Aoidos.Core.YouTube;

namespace Aoidos.Core.Providers;

public sealed record PlaybackFallbackResult(
    string? LocalFilePath = null,
    string? ResolvedYouTubeVideoId = null,
    string? DirectStreamUrl = null,
    string? SourceLabel = null,
    string? VersionTitle = null);

public sealed record PlaylistImportResult(bool Success, Playlist? Playlist, string? Message);

/// <summary>
/// Central Unified Hub & multi-source provider router.
/// Combines YouTube Music, Spotify, Local Offline Library, Audius (Free/Open), and Custom/Imported playlists
/// into a single deduplicated experience — plus a 4-layer redundant playback resolver.
/// </summary>
public sealed partial class MusicProviderRouter : IYtMusicClient, IDisposable
{
    private readonly UserPreferences _prefs;
    private readonly LocalPreferencesStore _prefsStore;
    private readonly Dictionary<string, IYtMusicClient> _providers;
    private readonly YouTubeVersionStore _youTubeVersions = new();

    private const string YouTubeId = "youtube-music";
    private const string SpotifyId = "spotify";
    private static readonly Task<IReadOnlyList<HomeSection>> EmptyHome = Task.FromResult<IReadOnlyList<HomeSection>>([]);
    private static readonly Task<IReadOnlyList<Track>> NoTracks = Task.FromResult<IReadOnlyList<Track>>([]);
    private readonly HomeFeedCacheStore _homeCache = new();
    private readonly SemaphoreSlim _homeGate = new(1, 1);
    private readonly object _homeLock = new();
    private IReadOnlyList<HomeSection> _youTubeHome = [];
    private IReadOnlyList<HomeSection> _youTubeExtraHome = [];
    private IReadOnlyList<HomeSection> _spotifyHome = [];
    private IReadOnlyList<HomeSection> _offlineHome = [];

    public MusicProviderRouter(UserPreferences prefs, LocalPreferencesStore prefsStore)
    {
        _prefs = prefs;
        _prefsStore = prefsStore;

        YouTube = new AdaptiveYtMusicClient();
        Spotify = new SpotifyMusicProvider();
        Local = new LocalMusicProvider(prefs);
        Audius = new AudiusMusicProvider();
        CustomPlaylists = new CustomPlaylistStore();
        LikedTracks = new LikedTracksStore();
        PlayHistory = new PlayHistoryStore();
        GeneratedPlaylists = new GeneratedPlaylistStore();

        _providers = new Dictionary<string, IYtMusicClient>(StringComparer.OrdinalIgnoreCase)
        {
            ["youtube-music"] = YouTube,
            ["spotify"] = Spotify,
            ["local"] = Local,
            ["audius"] = Audius
        };

        // Unified Hub is always the default mode
        if (!_prefs.ActiveSourceId.Equals("unified", StringComparison.OrdinalIgnoreCase))
        {
            _prefs.ActiveSourceId = "unified";
            _prefsStore.Save(_prefs);
        }
    }

    public AdaptiveYtMusicClient YouTube { get; }
    public SpotifyMusicProvider Spotify { get; }
    public LocalMusicProvider Local { get; }
    public AudiusMusicProvider Audius { get; }
    public CustomPlaylistStore CustomPlaylists { get; }
    public LikedTracksStore LikedTracks { get; }
    public PlayHistoryStore PlayHistory { get; }
    public GeneratedPlaylistStore GeneratedPlaylists { get; }

    public string ActiveSourceId => "unified";
    public bool IsUnifiedMode => true;

    public string ActiveSourceBadge
    {
        get
        {
            if (IsUnifiedMode)
            {
                var parts = new List<string>(3);
                if (YouTube.IsConnected) parts.Add("YT");
                if (Spotify.IsConnected) parts.Add("Spotify");
                if (_prefs.LocalMusicFolders.Count > 0) parts.Add("Local");
                if (Spotify.IsConnected && Spotify.LastSyncedAt is null)
                    return "Atualizar Spotify";
                return parts.Count switch
                {
                    0 => "Hub · Conectar",
                    1 when YouTube.IsConnected => YouTube.AccountDisplayName,
                    1 when Spotify.IsConnected => Spotify.AccountDisplayName,
                    _ => $"Hub · {string.Join(" + ", parts)}"
                };
            }

            return ActiveSourceId switch
            {
                "spotify" => Spotify.IsConnected ? Spotify.AccountDisplayName : "Spotify · Conectar",
                "local" => "Biblioteca local",
                "audius" => "Audius · Grátis",
                _ => YouTube.AccountDisplayName
            };
        }
    }

    public bool IsActiveSourceReady => ActiveSourceId switch
    {
        "unified" => YouTube.IsConnected || Spotify.IsConnected || _prefs.LocalMusicFolders.Count > 0,
        "spotify" => Spotify.IsConnected,
        "local" => true,
        "audius" => true,
        _ => YouTube.IsConnected
    };

    public void SelectSource(string sourceId)
    {
        if (!sourceId.Equals("unified", StringComparison.OrdinalIgnoreCase) &&
            !_providers.ContainsKey(sourceId))
        {
            return;
        }

        _prefs.ActiveSourceId = sourceId;
        _prefsStore.Save(_prefs);
    }

    public void AddLocalFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        if (!_prefs.LocalMusicFolders.Contains(folderPath, StringComparer.OrdinalIgnoreCase))
        {
            _prefs.LocalMusicFolders.Add(folderPath);
            _prefsStore.Save(_prefs);
        }

        Local.InvalidateScan();
    }

    public void RegisterCustomProvider(IMusicSourceProvider provider)
    {
        _providers[provider.ProviderId] = provider;
    }

    public void SavePlaylistOrder(IReadOnlyList<string> orderedIds)
    {
        _prefs.PlaylistOrder = orderedIds.ToList();
        _prefsStore.Save(_prefs);
    }

    /// <summary>Likes or unlikes at once; the service that owns the track is told in the background.</summary>
    public bool ToggleLikeTrack(Track track)
    {
        var nowLiked = LikedTracks.Toggle(track);
        _ = TellServiceAsync();
        return nowLiked;

        async Task TellServiceAsync()
        {
            try
            {
                await ToggleLikeAsync(track.Id).ConfigureAwait(false);
            }
            catch
            {
                // Offline: the like is already saved in Aoidos
            }
        }
    }

    private const string SavedIdPrefix = "custom:saved:";

    /// <summary>Playlists made by Aoidos change every day or week, so the user can keep a copy.</summary>
    public static bool CanSavePlaylist(Playlist playlist) =>
        playlist.TrackCount > 0 &&
        (playlist.Id.StartsWith(SavedIdPrefix, StringComparison.Ordinal) ||
         (playlist.Id.StartsWith("aoidos:", StringComparison.Ordinal) && !playlist.IsLikedCollection));

    public bool IsPlaylistSaved(Playlist playlist) => CustomPlaylists.GetById(SavedIdOf(playlist)) is not null;

    /// <summary>Adds a copy to the user's playlists, or takes it out again. Returns whether it is saved now.</summary>
    public bool ToggleSavedPlaylist(Playlist playlist)
    {
        if (IsPlaylistSaved(playlist))
        {
            CustomPlaylists.DeletePlaylist(SavedIdOf(playlist));
            return false;
        }

        var isCopy = playlist.Id.StartsWith(SavedIdPrefix, StringComparison.Ordinal);
        CustomPlaylists.SavePlaylist(isCopy ? playlist : new Playlist
        {
            Id = SavedIdOf(playlist),
            Title = $"{playlist.Title} · {DayOf(playlist):dd/MM}",
            Subtitle = $"Aoidos · {playlist.TrackCount} faixas",
            Description = playlist.Subtitle,
            Category = "Salva por você",
            SourceId = "aoidos",
            Tracks = playlist.Tracks,
            AccentHex = playlist.AccentHex,
            CoverStartHex = playlist.CoverStartHex,
            CoverEndHex = playlist.CoverEndHex,
            Monogram = playlist.Monogram,
            ArtworkUrl = playlist.ArtworkUrl
        });
        return true;
    }

    private string SavedIdOf(Playlist playlist)
    {
        if (playlist.Id.StartsWith(SavedIdPrefix, StringComparison.Ordinal))
            return playlist.Id;

        // Generated playlists carry their date in the id; the ones from the local history are always today's
        var hasDate = TryReadDate(playlist.Id, out _);
        return SavedIdPrefix + playlist.Id + (hasDate ? string.Empty : $":{DateTime.Now:yyyyMMdd}");
    }

    private static DateOnly DayOf(Playlist playlist) =>
        TryReadDate(playlist.Id, out var day) ? day : DateOnly.FromDateTime(DateTime.Now);

    private static bool TryReadDate(string id, out DateOnly day) =>
        DateOnly.TryParseExact(id[(id.LastIndexOf(':') + 1)..], "yyyyMMdd", out day);

    /// <summary>
    /// Creates a new custom playlist (with optional cover photo and selected tracks)
    /// or imports tracks directly from a Spotify or YouTube Music URL.
    /// </summary>
    public async Task<PlaylistImportResult> CreateOrImportPlaylistAsync(
        string? customName,
        string? linkUrl,
        string? customCoverPath = null,
        IReadOnlyList<Track>? selectedTracks = null,
        CancellationToken ct = default)
    {
        var trimmedName = customName?.Trim();
        var trimmedUrl = linkUrl?.Trim();
        var coverOverride = !string.IsNullOrWhiteSpace(customCoverPath) && File.Exists(customCoverPath)
            ? customCoverPath
            : null;
        var extraTracks = selectedTracks ?? Array.Empty<Track>();

        if (!string.IsNullOrWhiteSpace(trimmedUrl))
        {
            if (SpotifyMusicProvider.IsSpotifyUrl(trimmedUrl))
            {
                var spPlaylist = await Spotify.ImportFromUrlAsync(trimmedUrl, trimmedName, ct).ConfigureAwait(false);
                if (spPlaylist is null || spPlaylist.Tracks.Count == 0)
                    return new PlaylistImportResult(false, null, "Não foi possível ler essa playlist do Spotify. Verifique se ela é pública ou conecte sua conta Spotify.");

                var mergedTracks = MergeTrackLists(spPlaylist.Tracks, extraTracks);
                var finalSp = new Playlist
                {
                    Id = spPlaylist.Id,
                    Title = spPlaylist.Title,
                    Subtitle = $"Spotify · {mergedTracks.Count} faixas",
                    Description = spPlaylist.Description,
                    Category = "Spotify",
                    SourceId = "spotify",
                    Tracks = mergedTracks,
                    AccentHex = spPlaylist.AccentHex,
                    CoverStartHex = spPlaylist.CoverStartHex,
                    CoverEndHex = spPlaylist.CoverEndHex,
                    Monogram = spPlaylist.Monogram,
                    ArtworkUrl = coverOverride ?? spPlaylist.ArtworkUrl
                };
                CustomPlaylists.SavePlaylist(finalSp);
                return new PlaylistImportResult(true, finalSp, $"Importada \"{finalSp.Title}\" ({finalSp.Tracks.Count} faixas).");
            }

            var ytListId = ExtractYouTubePlaylistId(trimmedUrl);
            if (!string.IsNullOrWhiteSpace(ytListId))
            {
                var ytPlaylist = await YouTube.GetPlaylistByIdAsync(ytListId, ct).ConfigureAwait(false);
                if (ytPlaylist is null || ytPlaylist.Tracks.Count == 0)
                    return new PlaylistImportResult(false, null, "Não foi possível ler essa playlist do YouTube. Verifique o link ou, se ela for privada, conecte sua conta.");

                var title = !string.IsNullOrWhiteSpace(trimmedName) ? trimmedName : ytPlaylist.Title;
                var mergedTracks = MergeTrackLists(ytPlaylist.Tracks, extraTracks);
                var saved = new Playlist
                {
                    Id = $"custom:yt:{ytListId}",
                    Title = title,
                    Subtitle = $"YouTube · {mergedTracks.Count} faixas",
                    Description = ytPlaylist.Description,
                    Category = "YouTube Music",
                    SourceId = "youtube-music",
                    Tracks = mergedTracks,
                    AccentHex = ytPlaylist.AccentHex,
                    CoverStartHex = ytPlaylist.CoverStartHex,
                    CoverEndHex = ytPlaylist.CoverEndHex,
                    Monogram = MakeMonogram(title),
                    ArtworkUrl = coverOverride ?? ytPlaylist.ArtworkUrl
                };
                CustomPlaylists.SavePlaylist(saved);
                return new PlaylistImportResult(true, saved, $"Importada \"{saved.Title}\" ({saved.Tracks.Count} faixas).");
            }

            return new PlaylistImportResult(false, null, "Link não reconhecido. Cole um link de playlist/álbum do Spotify ou YouTube Music.");
        }

        if (string.IsNullOrWhiteSpace(trimmedName))
            return new PlaylistImportResult(false, null, "Digite um nome para a playlist ou cole um link do Spotify/YouTube.");

        var custom = new Playlist
        {
            Id = $"custom:pl:{Guid.NewGuid():N}"[..20],
            Title = trimmedName,
            Subtitle = extraTracks.Count > 0 ? $"Aoidos · {extraTracks.Count} faixas" : "Playlist · Aoidos",
            Description = "Playlist criada no Aoidos.",
            Category = "Sua playlist",
            SourceId = "aoidos",
            Tracks = extraTracks.ToList(),
            AccentHex = "#D4A574",
            CoverStartHex = "#1B212A",
            CoverEndHex = "#0E1115",
            Monogram = MakeMonogram(trimmedName),
            ArtworkUrl = coverOverride
        };

        CustomPlaylists.SavePlaylist(custom);
        return new PlaylistImportResult(true, custom, $"Playlist \"{custom.Title}\" criada!");
    }

    /// <summary>
    /// 4-layer redundant audio fallback resolver:
    /// 1) Local offline library match (0ms)
    /// 2) Cached track -> YouTube videoId mapping
    /// 3) YouTube Music InnerTube search match
    /// 4) Audius free/open MP3 stream fallback
    /// </summary>
    public async Task<PlaybackFallbackResult> ResolvePlaybackFallbackAsync(
        Track track,
        bool skipYouTube = false,
        CancellationToken ct = default)
    {
        // 1) Local offline library match (instant, zero network)
        if (!string.IsNullOrEmpty(track.LocalFilePath) && File.Exists(track.LocalFilePath))
            return new PlaybackFallbackResult(LocalFilePath: track.LocalFilePath, SourceLabel: "Local");

        var localMatch = Local.TryFindMatchingLocalFile(track.Title, track.Artist);
        if (localMatch is not null)
            return new PlaybackFallbackResult(LocalFilePath: localMatch, SourceLabel: "Local · Match");

        // 2) YouTube Music InnerTube search match (when not skipped & not already a raw YouTube videoId)
        if (!skipYouTube)
        {
            var version = await FindOnYouTubeAsync(track, ct).ConfigureAwait(false);
            if (version is not null)
                return new PlaybackFallbackResult(ResolvedYouTubeVideoId: version.VideoId, SourceLabel: "YT Music", VersionTitle: Describe(version.Title, version.Artist));
        }

        // 3) Free/Open Audius fallback (zero login, always available if YouTube fails/blocks)
        try
        {
            var query = $"{track.Title} {track.Artist}".Trim();
            var audiusResult = await Audius.SearchAsync(query, ct).ConfigureAwait(false);
            // Audius is mostly independent uploads and remixes, so only a sure match will do
            var bestAudius = TrackMatcher.FindBest(track, audiusResult.Tracks, TrackMatcher.Certain);
            if (bestAudius is not null && !string.IsNullOrWhiteSpace(bestAudius.DirectStreamUrl))
            {
                return new PlaybackFallbackResult(DirectStreamUrl: bestAudius.DirectStreamUrl, SourceLabel: "Audius · Fallback", VersionTitle: Describe(bestAudius.Title, bestAudius.Artist));
            }
        }
        catch { }

        return new PlaybackFallbackResult();
    }

    /// <summary>
    /// The original recording on YouTube Music, or null when it is not there. Playing nothing beats playing
    /// a remix or a slowed-down upload in its place.
    /// </summary>
    private async Task<YouTubeVersionStore.Version?> FindOnYouTubeAsync(Track track, CancellationToken ct)
    {
        if (_youTubeVersions.Find(track.Id) is { } known)
            return known;

        var firstArtist = track.Artist.Split([',', '&', '•'], StringSplitOptions.TrimEntries)[0];
        var searches = new Func<Task<IReadOnlyList<Track>>>[]
        {
            () => YouTube.SearchSongsAsync($"{firstArtist} {track.Title}", ct),
            () => YouTube.SearchSongsAsync($"{track.Title} {track.Artist} {track.Album}", ct),
            async () => (await YouTube.SearchAsync($"{firstArtist} {track.Title}", ct).ConfigureAwait(false)).Tracks
        };

        var results = new List<Track>();
        foreach (var search in searches)
        {
            try
            {
                results.AddRange(await search().ConfigureAwait(false));
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }

            if (TrackMatcher.FindBest(track, results, TrackMatcher.Certain) is not null)
                break;
        }

        var best = TrackMatcher.FindBest(track, results);
        return best is null ? null : _youTubeVersions.Save(track.Id, best);
    }

    /// <summary>What YouTube calls a song from another service, once it has been looked up.</summary>
    public (string Title, string Artist)? FindYouTubeName(string trackId) =>
        _youTubeVersions.Find(trackId) is { } version ? (version.Title, version.Artist) : null;

    private static string Describe(string title, string artist) => $"{title} — {artist}";

    /// <summary>Suggestions leave out sped-up and slowed-down versions, unless that is what the user is listening to.</summary>
    private static IReadOnlyList<Track> WithoutAltered(Track seed, IReadOnlyList<Track> suggestions) =>
        TrackMatcher.IsAltered(seed) ? suggestions : suggestions.Where(t => !TrackMatcher.IsAltered(t)).ToList();

    private IYtMusicClient ActiveSingle => _providers.TryGetValue(_prefs.ActiveSourceId, out var p) ? p : YouTube;

    // Without an account, YouTube's general feed is only shown when there is nothing of the user's own
    public bool HasMoreHomeSections => (YouTube.IsConnected || !Spotify.IsConnected) && YouTube.HasMoreHomeSections;

    /// <summary>Home feed from memory or disk, without any network request. Empty on the very first run.</summary>
    public IReadOnlyList<HomeSection> GetCachedHomeFeed()
    {
        lock (_homeLock)
        {
            if (YouTube.IsConnected && _youTubeHome.Count == 0)
                _youTubeHome = _homeCache.Load(YouTubeId);
            if (Spotify.IsConnected && _spotifyHome.Count == 0)
                _spotifyHome = _homeCache.Load(SpotifyId);

            return ComposeHomeFeedLocked();
        }
    }

    /// <summary>Drops a service's saved feed. Call it when an account is connected or disconnected.</summary>
    public void ForgetHomeFeed(string sourceId)
    {
        _homeCache.Clear(sourceId);
        GeneratedPlaylists.Clear();
        lock (_homeLock)
        {
            if (sourceId == SpotifyId)
            {
                _spotifyHome = [];
                return;
            }

            _youTubeHome = [];
            _youTubeExtraHome = [];
        }
    }

    public async Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.GetHomeFeedAsync(moodFilter, ct).ConfigureAwait(false);

        await _homeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ytTask = YouTube.IsConnected ? TryFetchHomeAsync(YouTube, moodFilter, ct) : EmptyHome;
            var spTask = Spotify.IsConnected ? TryFetchHomeAsync(Spotify, moodFilter, ct) : EmptyHome;
            var offlineTask = YouTube.IsConnected || Spotify.IsConnected
                ? EmptyHome
                : FetchHomeWithoutAccountsAsync(moodFilter, ct);
            await Task.WhenAll(ytTask, spTask, offlineTask).ConfigureAwait(false);

            lock (_homeLock)
            {
                // A failed request keeps the previous feed on screen instead of blanking that service
                if (HasRecommendations(ytTask.Result))
                {
                    _youTubeHome = ytTask.Result;
                    _youTubeExtraHome = [];
                    _homeCache.Save(YouTubeId, _youTubeHome);
                }

                if (HasRecommendations(spTask.Result))
                {
                    _spotifyHome = spTask.Result;
                    _homeCache.Save(SpotifyId, _spotifyHome);
                }

                _offlineHome = offlineTask.Result;
                if (!YouTube.IsConnected)
                    _youTubeExtraHome = [];
            }

            return GetCachedHomeFeed();
        }
        finally
        {
            _homeGate.Release();
        }
    }

    /// <summary>Takes the Spotify part of the home feed from the copy on this PC, without asking YouTube for the rest again.</summary>
    public async Task ReloadSpotifyHomeAsync(CancellationToken ct = default)
    {
        await _homeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sections = await TryFetchHomeAsync(Spotify, null, ct).ConfigureAwait(false);
            lock (_homeLock)
            {
                if (!HasRecommendations(sections))
                    return;

                _spotifyHome = sections;
                _homeCache.Save(SpotifyId, _spotifyHome);
            }
        }
        finally
        {
            _homeGate.Release();
        }
    }

    /// <summary>Loads one more page of YouTube Music sections and returns the whole feed with them at the end.</summary>
    public async Task<IReadOnlyList<HomeSection>> GetMoreHomeSectionsAsync(CancellationToken ct = default)
    {
        await _homeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var more = await YouTube.GetMoreHomeSectionsAsync(ct).ConfigureAwait(false);
            lock (_homeLock)
                _youTubeExtraHome = [.. _youTubeExtraHome, .. more];

            return GetCachedHomeFeed();
        }
        finally
        {
            _homeGate.Release();
        }
    }

    private async Task<IReadOnlyList<HomeSection>> FetchHomeWithoutAccountsAsync(string? moodFilter, CancellationToken ct)
    {
        if (_prefs.LocalMusicFolders.Count > 0)
            return await TryFetchHomeAsync(Local, moodFilter, ct).ConfigureAwait(false);

        var popular = await TryFetchHomeAsync(YouTube, moodFilter, ct).ConfigureAwait(false);
        return popular.Any(s => s.HasContent) ? popular : await TryFetchHomeAsync(Audius, moodFilter, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<HomeSection>> TryFetchHomeAsync(IYtMusicClient client, string? moodFilter, CancellationToken ct)
    {
        try
        {
            return await client.GetHomeFeedAsync(moodFilter, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return [];
        }
    }

    private static bool HasRecommendations(IReadOnlyList<HomeSection> sections) =>
        sections.Any(s => s.Layout != HomeSectionLayout.RankedTrackList && s.HasContent);

    private IReadOnlyList<HomeSection> ComposeHomeFeedLocked()
    {
        var customSection = new HomeSection
        {
            Id = "hub-custom",
            Title = "Suas playlists do Aoidos",
            Subtitle = "Criadas ou importadas por você",
            Layout = HomeSectionLayout.PlaylistCarousel,
            Playlists = CustomPlaylists.LoadAll()
        };

        var personalSection = new HomeSection
        {
            Id = "hub-personal",
            Title = "Do seu jeito",
            Subtitle = "Montadas neste PC com o que você ouve",
            Layout = HomeSectionLayout.PlaylistCarousel,
            Playlists = BuildPersonalPlaylists()
        };

        if (!YouTube.IsConnected && !Spotify.IsConnected)
        {
            var offline = _offlineHome.Concat(_youTubeExtraHome).Where(s => s.HasContent).ToList();
            if (customSection.HasContent)
                offline.Insert(Math.Min(1, offline.Count), customSection);
            if (personalSection.HasContent)
                offline.Insert(Math.Min(1, offline.Count), personalSection);
            return offline;
        }

        var yt = YouTube.IsConnected ? _youTubeHome : [];
        var sp = Spotify.IsConnected ? _spotifyHome : [];
        if (yt.Count == 0 && sp.Count == 0)
            return [];

        var bothConnected = yt.Count > 0 && sp.Count > 0;
        var feed = new List<HomeSection>();

        var quick = InterleaveDeduplicated(
            TracksOf(yt, HomeSectionLayout.QuickPicksGrid),
            TracksOf(sp, HomeSectionLayout.QuickPicksGrid),
            12);
        if (quick.Count > 0)
        {
            feed.Add(new HomeSection
            {
                Id = "hub-quick-picks",
                Title = "Ouvir novamente",
                Subtitle = bothConnected
                    ? "Mistura do seu Spotify e YouTube Music"
                    : (sp.Count > 0 ? "Direto do seu Spotify" : "Direto do seu feed do YouTube Music"),
                Layout = HomeSectionLayout.QuickPicksGrid,
                Tracks = ApplyLikedState(quick)
            });
        }

        if (personalSection.HasContent)
            feed.Add(personalSection);
        if (customSection.HasContent)
            feed.Add(customSection);

        // Alternate the two services so neither one takes over the top of the page
        var ytRows = yt.Where(s => s.Layout == HomeSectionLayout.PlaylistCarousel).ToList();
        var spRows = sp.Where(s => s.Layout == HomeSectionLayout.PlaylistCarousel).ToList();
        for (int i = 0; i < Math.Max(ytRows.Count, spRows.Count); i++)
        {
            if (i < spRows.Count) feed.Add(spRows[i]);
            if (i < ytRows.Count) feed.Add(ytRows[i]);
        }

        var played = PlayHistory.MostPlayed(8, MinPlaysToRank);
        var top = MergeTrackLists(played, InterleaveDeduplicated(
            TracksOf(sp, HomeSectionLayout.RankedTrackList),
            TracksOf(yt, HomeSectionLayout.RankedTrackList),
            16)).Take(8).ToList();
        if (top.Count > 0)
        {
            feed.Insert(Math.Min(4, feed.Count), new HomeSection
            {
                Id = "hub-most-played",
                Title = "Mais ouvidas",
                Subtitle = played.Count == top.Count
                    ? "O que você mais tocou no Aoidos"
                    : played.Count > 0
                        ? "O que você mais tocou no Aoidos, completado com destaques das suas contas"
                        : bothConnected
                            ? "Destaques do seu Spotify e YouTube Music"
                            : "Destaques da sua conta",
                Layout = HomeSectionLayout.RankedTrackList,
                Tracks = ApplyLikedState(top)
            });
        }

        // Extra pages always go last, so nothing moves above what the user is looking at
        if (YouTube.IsConnected)
            feed.AddRange(_youTubeExtraHome);

        return feed;
    }

    // A song heard only once is not a favorite yet
    private const int MinPlaysToRank = 2;
    private const int MinPersonalTracks = 6;
    private const int MaxPersonalTracks = 40;
    private const string MomentIdPrefix = "aoidos:moment:";
    private const string ForgottenId = "aoidos:forgotten";

    /// <summary>
    /// Today's generated playlists, then the ones made from the local history. None of this makes a request,
    /// and the local ones only show up once there is enough to fill them.
    /// </summary>
    private List<Playlist> BuildPersonalPlaylists()
    {
        var generated = GeneratedPlaylists.Current.All();
        var momentId = MomentIdPrefix + PlayHistory.CurrentPeriod.ToString().ToLowerInvariant();
        var local = new[] { BuildPersonalPlaylist(momentId), BuildPersonalPlaylist(ForgottenId) }
            .Where(p => p.TrackCount >= MinPersonalTracks);
        return generated.Concat(local).ToList();
    }

    private Playlist BuildPersonalPlaylist(string id)
    {
        var (title, subtitle, monogram, tracks) = id == ForgottenId
            ? ("Voltar a ouvir", "Favoritas que você não toca há um tempo", "VO",
                PlayHistory.Forgotten(LikedTracks.LoadLikedTracks(), MaxPersonalTracks))
            : id[MomentIdPrefix.Length..] switch
            {
                "morning" => ("Sua manhã", "O que você costuma ouvir de manhã", "SM", PlayHistory.ForPeriod(DayPeriod.Morning, MaxPersonalTracks)),
                "afternoon" => ("Sua tarde", "O que você costuma ouvir à tarde", "ST", PlayHistory.ForPeriod(DayPeriod.Afternoon, MaxPersonalTracks)),
                _ => ("Sua noite", "O que você costuma ouvir à noite", "SN", PlayHistory.ForPeriod(DayPeriod.Night, MaxPersonalTracks))
            };

        return new Playlist
        {
            Id = id,
            Title = title,
            Subtitle = subtitle,
            Description = $"{subtitle}. Montada neste PC com o seu histórico.",
            Category = "Aoidos",
            SourceId = "aoidos",
            Tracks = ApplyLikedState(tracks),
            AccentHex = "#D4A574",
            CoverStartHex = "#1B212A",
            CoverEndHex = "#0E1115",
            Monogram = monogram,
            ArtworkUrl = tracks.FirstOrDefault(t => !string.IsNullOrEmpty(t.ArtworkUrl))?.ArtworkUrl
        };
    }

    private static IReadOnlyList<Track> TracksOf(IReadOnlyList<HomeSection> sections, HomeSectionLayout layout) =>
        sections.FirstOrDefault(s => s.Layout == layout)?.Tracks ?? [];

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        var custom = CustomPlaylists.LoadAll();
        var aoidosLiked = CreateAoidosCurtidasSummary();

        var merged = new List<Playlist> { aoidosLiked };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { aoidosLiked.Id };

        if (!IsUnifiedMode)
        {
            var single = await ActiveSingle.GetUserPlaylistsAsync(ct).ConfigureAwait(false);
            foreach (var pl in custom.Concat(single))
            {
                if (seen.Add(pl.Id))
                    merged.Add(pl);
            }
            return ApplySavedPlaylistOrder(merged);
        }

        var ytTask = YouTube.IsConnected
            ? YouTube.GetUserPlaylistsAsync(ct)
            : Task.FromResult<IReadOnlyList<Playlist>>(Array.Empty<Playlist>());
        var spTask = Spotify.IsConnected
            ? Spotify.GetUserPlaylistsAsync(ct)
            : Task.FromResult<IReadOnlyList<Playlist>>(Array.Empty<Playlist>());
        var localTask = _prefs.LocalMusicFolders.Count > 0
            ? Local.GetUserPlaylistsAsync(ct)
            : Task.FromResult<IReadOnlyList<Playlist>>(Array.Empty<Playlist>());

        await Task.WhenAll(ytTask, spTask, localTask).ConfigureAwait(false);

        // Keep Aoidos Curtidas, Curtidas · YouTube, and Curtidas · Spotify neatly separated!
        var ytPlaylists = ytTask.Result.Select(NormalizeYouTubeLikedPlaylist).ToList();
        var spPlaylists = spTask.Result;
        var localPlaylists = localTask.Result;

        // Place source-specific Curtidas right under Aoidos Curtidas by default (user can drag-reorder freely)
        foreach (var pl in ytPlaylists.Where(p => p.IsLikedCollection).Concat(spPlaylists.Where(p => p.IsLikedCollection)))
        {
            if (seen.Add(pl.Id))
                merged.Add(pl);
        }

        foreach (var pl in custom.Concat(ytPlaylists).Concat(spPlaylists).Concat(localPlaylists))
        {
            if (seen.Add(pl.Id))
                merged.Add(pl);
        }

        return ApplySavedPlaylistOrder(merged);
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
        if (playlistId.Equals("aoidos:liked", StringComparison.OrdinalIgnoreCase))
        {
            var aoidosOnly = LikedTracks.LoadLikedTracks();
            return new Playlist
            {
                Id = "aoidos:liked",
                Title = "Curtidas",
                Subtitle = aoidosOnly.Count > 0 ? $"Aoidos · {aoidosOnly.Count} faixas" : "Aoidos · Nenhuma faixa ainda",
                Description = "Músicas que você curtiu diretamente no Aoidos.",
                Category = "Aoidos",
                SourceId = "aoidos",
                Tracks = aoidosOnly,
                IsLikedCollection = true,
                AccentHex = "#D4A574",
                CoverStartHex = "#1B212A",
                CoverEndHex = "#0E1115",
                Monogram = "M1"
            };
        }

        if (playlistId == ForgottenId || playlistId.StartsWith(MomentIdPrefix, StringComparison.Ordinal))
            return BuildPersonalPlaylist(playlistId);

        if (playlistId.StartsWith("aoidos:", StringComparison.Ordinal))
        {
            var generated = GeneratedPlaylists.Current.All().FirstOrDefault(p => p.Id == playlistId);
            if (generated is not null)
                ApplyLikedState(generated.Tracks);
            return generated;
        }

        if (playlistId.Equals("VLLM", StringComparison.OrdinalIgnoreCase) ||
            playlistId.Equals("LM", StringComparison.OrdinalIgnoreCase))
        {
            var ytLiked = await YouTube.GetLikedTracksAsync(ct).ConfigureAwait(false);
            return new Playlist
            {
                Id = "VLLM",
                Title = "Curtidas · YouTube",
                Subtitle = ytLiked.Count > 0 ? $"YouTube Music · {ytLiked.Count} faixas" : "YouTube Music",
                Description = "Faixas marcadas como gostei na sua conta do YouTube Music.",
                Category = "YouTube Music",
                SourceId = "youtube-music",
                Tracks = ytLiked,
                IsLikedCollection = true,
                AccentHex = "#D4A574",
                CoverStartHex = "#2A241E",
                CoverEndHex = "#101318",
                Monogram = "★"
            };
        }

        if (playlistId.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
            return CustomPlaylists.GetById(playlistId);

        if (playlistId.StartsWith("sp:", StringComparison.OrdinalIgnoreCase))
            return await Spotify.GetPlaylistByIdAsync(playlistId, ct).ConfigureAwait(false);

        if (playlistId.StartsWith("local-", StringComparison.OrdinalIgnoreCase))
            return await Local.GetPlaylistByIdAsync(playlistId, ct).ConfigureAwait(false);

        if (playlistId.StartsWith("audius-", StringComparison.OrdinalIgnoreCase))
            return await Audius.GetPlaylistByIdAsync(playlistId, ct).ConfigureAwait(false);

        return await YouTube.GetPlaylistByIdAsync(playlistId, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return ApplyLikedState(await ActiveSingle.GetMostPlayedAsync(ct).ConfigureAwait(false));

        var ytTask = YouTube.IsConnected ? YouTube.GetMostPlayedAsync(ct) : NoTracks;
        var spTask = Spotify.IsConnected
            ? Spotify.GetMostPlayedAsync(ct)
            : Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);
        var highlights = InterleaveDeduplicated(spTask.Result, ytTask.Result, 40);
        return ApplyLikedState(MergeTrackLists(PlayHistory.MostPlayed(40, MinPlaysToRank), highlights).Take(40).ToList());
    }

    public async Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default)
    {
        var localLiked = LikedTracks.LoadLikedTracks();

        IReadOnlyList<Track> remoteTracks;
        if (!IsUnifiedMode)
        {
            remoteTracks = await ActiveSingle.GetLikedTracksAsync(ct).ConfigureAwait(false);
        }
        else
        {
            var ytTask = YouTube.IsConnected ? YouTube.GetLikedTracksAsync(ct) : NoTracks;
            var spTask = Spotify.IsConnected
                ? Spotify.GetLikedTracksAsync(ct)
                : Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());
            await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);
            remoteTracks = InterleaveDeduplicated(spTask.Result, ytTask.Result, 100);
        }

        var result = new List<Track>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in localLiked.Concat(remoteTracks))
        {
            if (LikedTracks.IsExplicitlyUnliked(t.Id))
                continue;

            t.IsLiked = true;
            if (seen.Add(BuildTrackDedupeKey(t)))
                result.Add(t);
        }

        return result;
    }

    private Playlist CreateAoidosCurtidasSummary()
    {
        var localCount = LikedTracks.LoadLikedTracks().Count;
        return new Playlist
        {
            Id = "aoidos:liked",
            Title = "Curtidas",
            Subtitle = localCount > 0 ? $"Aoidos · {localCount} faixas" : "Aoidos · Suas curtidas",
            Description = "Músicas que você curtiu diretamente no Aoidos.",
            Category = "Aoidos",
            SourceId = "aoidos",
            Tracks = Array.Empty<Track>(),
            IsLikedCollection = true,
            AccentHex = "#D4A574",
            CoverStartHex = "#1B212A",
            CoverEndHex = "#0E1115",
            Monogram = "M1"
        };
    }

    private static Playlist NormalizeYouTubeLikedPlaylist(Playlist pl)
    {
        if (!pl.IsLikedCollection)
            return pl;

        return new Playlist
        {
            Id = pl.Id,
            Title = "Curtidas · YouTube",
            Subtitle = "YouTube Music",
            Description = pl.Description,
            Category = "YouTube Music",
            SourceId = "youtube-music",
            Tracks = pl.Tracks,
            IsLikedCollection = true,
            AccentHex = "#D4A574",
            CoverStartHex = "#2A241E",
            CoverEndHex = "#101318",
            Monogram = "★",
            ArtworkUrl = pl.ArtworkUrl
        };
    }

    private List<Playlist> ApplySavedPlaylistOrder(List<Playlist> playlists)
    {
        if (_prefs.PlaylistOrder.Count == 0)
            return playlists;

        var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _prefs.PlaylistOrder.Count; i++)
            orderMap[_prefs.PlaylistOrder[i]] = i;

        return playlists
            .Select((pl, idx) => (pl, rank: orderMap.TryGetValue(pl.Id, out var r) ? r : 10000 + idx))
            .OrderBy(x => x.rank)
            .Select(x => x.pl)
            .ToList();
    }

    private IReadOnlyList<Track> ApplyLikedState(IReadOnlyList<Track> tracks)
    {
        foreach (var t in tracks)
        {
            if (LikedTracks.IsExplicitlyLiked(t.Id))
                t.IsLiked = true;
            else if (LikedTracks.IsExplicitlyUnliked(t.Id))
                t.IsLiked = false;
        }
        return tracks;
    }

    private static List<Track> MergeTrackLists(IReadOnlyList<Track> primary, IReadOnlyList<Track> extra)
    {
        var result = new List<Track>(primary.Count + extra.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in primary.Concat(extra))
        {
            if (seen.Add(BuildTrackDedupeKey(t)))
                result.Add(t);
        }
        return result;
    }

    public async Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.GetHistoryTracksAsync(ct).ConfigureAwait(false);

        var ytTask = YouTube.IsConnected ? YouTube.GetHistoryTracksAsync(ct) : NoTracks;
        var spTask = Spotify.IsConnected
            ? Spotify.GetHistoryTracksAsync(ct)
            : Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);
        var fromServices = InterleaveDeduplicated(spTask.Result, ytTask.Result, 60);
        return ApplyLikedState(MergeTrackLists(PlayHistory.Recent(60), fromServices));
    }

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.SearchAsync(query, ct).ConfigureAwait(false);

        var ytTask = SearchYouTubeAsync(query, ct);
        var spTask = Spotify.SearchAsync(query, ct);
        var localTask = _prefs.LocalMusicFolders.Count > 0
            ? Local.SearchAsync(query, ct)
            : Task.FromResult(EmptyResult(query));

        await Task.WhenAll(ytTask, spTask, localTask).ConfigureAwait(false);

        // Audius has far fewer songs, so it only steps in when YouTube has nothing to offer
        var online = ytTask.Result.Tracks.Count > 0 ? ytTask.Result : await Audius.SearchAsync(query, ct).ConfigureAwait(false);
        var owned = MergeTrackLists(localTask.Result.Tracks, spTask.Result.Tracks);

        var tracks = InterleaveDeduplicated(online.Tracks, owned, 24);
        var playlists = InterleavePlaylists(localTask.Result.Playlists, online.Playlists, spTask.Result.Playlists, 12);
        return new SearchResult(query, tracks.FirstOrDefault(), tracks, playlists);
    }

    private async Task<SearchResult> SearchYouTubeAsync(string query, CancellationToken ct)
    {
        try
        {
            if (YouTube.IsConnected)
                return await YouTube.SearchAsync(query, ct).ConfigureAwait(false);

            // The general search tends to leave the original recordings out for visitors
            var songsTask = YouTube.SearchSongsAsync(query, ct);
            var generalTask = YouTube.SearchAsync(query, ct);
            await Task.WhenAll(songsTask, generalTask).ConfigureAwait(false);
            var tracks = MergeTrackLists(songsTask.Result, generalTask.Result.Tracks);
            return generalTask.Result with { TopTrack = tracks.FirstOrDefault(), Tracks = tracks };
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return EmptyResult(query);
        }
    }

    private static SearchResult EmptyResult(string query) => new(query, null, [], []);

    public async Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default)
    {
        if (!IsUnifiedMode && ActiveSourceId is "local" or "audius")
            return await ActiveSingle.GetUpNextRadioAsync(seedTrack, ct).ConfigureAwait(false);

        IReadOnlyList<Track> radio = [];
        try
        {
            var effectiveSeed = await FindYouTubeVersionAsync(seedTrack, ct).ConfigureAwait(false);
            if (effectiveSeed is not null)
                radio = await YouTube.GetUpNextRadioAsync(effectiveSeed, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }

        if (radio.Count > 0)
            return WithoutAltered(seedTrack, radio);

        // Without a radio, the user's own files go on playing. Audius only has unrelated songs to offer,
        // so it is left for when there is nothing of the user's.
        if (_prefs.LocalMusicFolders.Count > 0)
            return await Local.GetUpNextRadioAsync(seedTrack, ct).ConfigureAwait(false);
        if (YouTube.IsConnected || Spotify.IsConnected)
            return [];

        return await Audius.GetUpNextRadioAsync(seedTrack, ct).ConfigureAwait(false);
    }

    /// <summary>YouTube Music radios need one of its own songs as the seed, so tracks from other sources are looked up there first.</summary>
    private async Task<Track?> FindYouTubeVersionAsync(Track track, CancellationToken ct)
    {
        if (track.SourceId == YouTubeId && !track.Id.StartsWith("sp:", StringComparison.OrdinalIgnoreCase))
            return track;

        var resolved = await ResolvePlaybackFallbackAsync(track, skipYouTube: false, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(resolved.ResolvedYouTubeVideoId))
            return null;

        return new Track
        {
            Id = resolved.ResolvedYouTubeVideoId,
            Title = track.Title,
            Artist = track.Artist,
            Album = track.Album,
            Duration = track.Duration,
            MoodTag = track.MoodTag,
            SourceId = YouTubeId,
            AccentHex = track.AccentHex,
            CoverStartHex = track.CoverStartHex,
            CoverEndHex = track.CoverEndHex,
            Monogram = track.Monogram
        };
    }

    /// <summary>
    /// Makes today's mixes and this week's discoveries if they are not ready yet. Returns whether Home has something new to show.
    /// The new songs come from YouTube Music radios, which do not need an account.
    /// </summary>
    public async Task<bool> RefreshGeneratedPlaylistsAsync(CancellationToken ct = default)
    {
        try
        {
            return await GeneratedPlaylists.RefreshAsync(GetKnownMusicAsync, GetRadioForAsync, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Offline: yesterday's playlists stay and the next visit to Home tries again
            return false;
        }
    }

    private async Task<KnownMusic> GetKnownMusicAsync(CancellationToken ct)
    {
        var ytLiked = YouTube.GetLikedTracksAsync(ct);
        var ytHistory = YouTube.GetHistoryTracksAsync(ct);
        var spLiked = Spotify.IsConnected ? Spotify.GetLikedTracksAsync(ct) : NoTracks;
        var spHistory = Spotify.IsConnected ? Spotify.GetHistoryTracksAsync(ct) : NoTracks;
        await Task.WhenAll(ytLiked, ytHistory, spLiked, spHistory).ConfigureAwait(false);

        var serviceHistory = InterleaveDeduplicated(ytHistory.Result, spHistory.Result, int.MaxValue);
        var liked = LikedTracks.LoadLikedTracks()
            .Concat(ytLiked.Result)
            .Concat(spLiked.Result)
            .Where(t => !LikedTracks.IsExplicitlyUnliked(t.Id));

        return new KnownMusic(
            Recent: MergeTrackLists(PlayHistory.Recent(int.MaxValue), serviceHistory),
            MostPlayed: PlayHistory.MostPlayed(int.MaxValue),
            Liked: liked.ToList());
    }

    private async Task<IReadOnlyList<Track>> GetRadioForAsync(Track seed, CancellationToken ct)
    {
        const int wholeRadio = 50;
        var ytSeed = await FindYouTubeVersionAsync(seed, ct).ConfigureAwait(false);
        return ytSeed is null ? [] : WithoutAltered(seed, await YouTube.GetRadioAsync(ytSeed, wholeRadio, ct).ConfigureAwait(false));
    }

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default) =>
        trackId.StartsWith("sp:", StringComparison.OrdinalIgnoreCase)
            ? Spotify.ToggleLikeAsync(trackId, ct)
            : YouTube.ToggleLikeAsync(trackId, ct);

    private static List<Track> InterleaveDeduplicated(IReadOnlyList<Track> first, IReadOnlyList<Track> second, int maxCount)
    {
        var result = new List<Track>(Math.Min(maxCount, first.Count + second.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int i = 0, j = 0;
        while (result.Count < maxCount && (i < first.Count || j < second.Count))
        {
            if (i < first.Count)
            {
                var t = first[i++];
                if (seen.Add(BuildTrackDedupeKey(t)))
                    result.Add(t);
            }

            if (result.Count < maxCount && j < second.Count)
            {
                var t = second[j++];
                if (seen.Add(BuildTrackDedupeKey(t)))
                    result.Add(t);
            }
        }

        return result;
    }

    private static List<Playlist> InterleavePlaylists(
        IReadOnlyList<Playlist> first,
        IReadOnlyList<Playlist> second,
        IReadOnlyList<Playlist> third,
        int maxCount)
    {
        var result = new List<Playlist>(maxCount);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(Playlist pl)
        {
            if (result.Count < maxCount && seen.Add(pl.Id))
                result.Add(pl);
        }

        foreach (var pl in first.Take(4))
            TryAdd(pl);

        int i = 0, j = 0;
        while (result.Count < maxCount && (i < second.Count || j < third.Count))
        {
            if (i < second.Count) TryAdd(second[i++]);
            if (j < third.Count) TryAdd(third[j++]);
        }

        return result;
    }

    internal static string BuildTrackDedupeKey(Track t)
    {
        var primaryArtist = t.Artist.Split([',', '&', '•'], StringSplitOptions.TrimEntries)[0];
        return $"{CleanForMatch(t.Title)}|{CleanForMatch(primaryArtist)}";
    }

    internal static string CleanForMatch(string text) =>
        NoiseSuffixRegex().Replace(text, string.Empty).Trim().ToLowerInvariant();

    private static string? ExtractYouTubePlaylistId(string url)
    {
        var m = YouTubeListParamRegex().Match(url);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string MakeMonogram(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
            return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";
        return title.Length >= 2 ? title[..2].ToUpperInvariant() : title.ToUpperInvariant();
    }

    [GeneratedRegex(@"[?&]list=([A-Za-z0-9_-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeListParamRegex();

    [GeneratedRegex(@"\s*[\(\[](?:feat\.?|ft\.?|part\.?|official.*|audio|lyric.*|visualizer|remaster.*|ao vivo)[\)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoiseSuffixRegex();

    public void Dispose()
    {
        YouTube.Dispose();
        Spotify.Dispose();
        Audius.Dispose();
        _homeGate.Dispose();
    }
}

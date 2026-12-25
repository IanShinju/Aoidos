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
    string? SourceLabel = null);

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
    private readonly ConcurrentDictionary<string, string> _trackToYouTubeId = new(StringComparer.OrdinalIgnoreCase);

    public MusicProviderRouter(UserPreferences prefs, LocalPreferencesStore prefsStore)
    {
        _prefs = prefs;
        _prefsStore = prefsStore;

        YouTube = new AdaptiveYtMusicClient();
        Spotify = new SpotifyMusicProvider();
        Local = new LocalMusicProvider(prefs);
        Audius = new AudiusMusicProvider();
        CustomPlaylists = new CustomPlaylistStore();

        _providers = new Dictionary<string, IYtMusicClient>(StringComparer.OrdinalIgnoreCase)
        {
            ["youtube-music"] = YouTube,
            ["spotify"] = Spotify,
            ["local"] = Local,
            ["audius"] = Audius
        };

        if (!_prefs.ActiveSourceId.Equals("unified", StringComparison.OrdinalIgnoreCase) &&
            !_providers.ContainsKey(_prefs.ActiveSourceId))
        {
            _prefs.ActiveSourceId = "unified";
        }
    }

    public AdaptiveYtMusicClient YouTube { get; }
    public SpotifyMusicProvider Spotify { get; }
    public LocalMusicProvider Local { get; }
    public AudiusMusicProvider Audius { get; }
    public CustomPlaylistStore CustomPlaylists { get; }

    public string ActiveSourceId => _prefs.ActiveSourceId;
    public bool IsUnifiedMode => _prefs.ActiveSourceId.Equals("unified", StringComparison.OrdinalIgnoreCase);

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

    /// <summary>
    /// Creates a new custom playlist or imports tracks directly from a Spotify or YouTube Music URL.
    /// </summary>
    public async Task<PlaylistImportResult> CreateOrImportPlaylistAsync(
        string? customName,
        string? linkUrl,
        CancellationToken ct = default)
    {
        var trimmedName = customName?.Trim();
        var trimmedUrl = linkUrl?.Trim();

        if (!string.IsNullOrWhiteSpace(trimmedUrl))
        {
            if (SpotifyMusicProvider.IsSpotifyUrl(trimmedUrl))
            {
                var spPlaylist = await Spotify.ImportFromUrlAsync(trimmedUrl, trimmedName, ct).ConfigureAwait(false);
                if (spPlaylist is null || spPlaylist.Tracks.Count == 0)
                    return new PlaylistImportResult(false, null, "Não foi possível ler essa playlist do Spotify. Verifique se ela é pública ou conecte sua conta Spotify.");

                CustomPlaylists.SavePlaylist(spPlaylist);
                return new PlaylistImportResult(true, spPlaylist, $"Importada \"{spPlaylist.Title}\" ({spPlaylist.Tracks.Count} faixas do Spotify).");
            }

            var ytListId = ExtractYouTubePlaylistId(trimmedUrl);
            if (!string.IsNullOrWhiteSpace(ytListId))
            {
                var ytPlaylist = await YouTube.GetPlaylistByIdAsync(ytListId, ct).ConfigureAwait(false);
                if (ytPlaylist is null || ytPlaylist.Tracks.Count == 0)
                    return new PlaylistImportResult(false, null, "Não foi possível ler essa playlist do YouTube. Conecte sua conta YouTube Music ou verifique o link.");

                var title = !string.IsNullOrWhiteSpace(trimmedName) ? trimmedName : ytPlaylist.Title;
                var saved = new Playlist
                {
                    Id = $"custom:yt:{ytListId}",
                    Title = title,
                    Subtitle = $"Importada do YouTube · {ytPlaylist.Tracks.Count} faixas",
                    Description = ytPlaylist.Description,
                    Category = "YouTube Music",
                    SourceId = "youtube-music",
                    Tracks = ytPlaylist.Tracks,
                    AccentHex = ytPlaylist.AccentHex,
                    CoverStartHex = ytPlaylist.CoverStartHex,
                    CoverEndHex = ytPlaylist.CoverEndHex,
                    Monogram = MakeMonogram(title),
                    ArtworkUrl = ytPlaylist.ArtworkUrl
                };
                CustomPlaylists.SavePlaylist(saved);
                return new PlaylistImportResult(true, saved, $"Importada \"{saved.Title}\" ({saved.Tracks.Count} faixas do YouTube).");
            }

            return new PlaylistImportResult(false, null, "Link não reconhecido. Cole um link de playlist/álbum do Spotify ou YouTube Music.");
        }

        if (string.IsNullOrWhiteSpace(trimmedName))
            return new PlaylistImportResult(false, null, "Digite um nome para a playlist ou cole um link do Spotify/YouTube.");

        var blank = new Playlist
        {
            Id = $"custom:pl:{Guid.NewGuid():N}"[..20],
            Title = trimmedName,
            Subtitle = "Playlist local · Aoidos",
            Description = "Playlist criada no Aoidos.",
            Category = "Sua playlist",
            SourceId = "custom",
            Tracks = Array.Empty<Track>(),
            AccentHex = "#D4A574",
            CoverStartHex = "#2B323D",
            CoverEndHex = "#101318",
            Monogram = MakeMonogram(trimmedName)
        };

        CustomPlaylists.SavePlaylist(blank);
        return new PlaylistImportResult(true, blank, $"Playlist \"{blank.Title}\" criada!");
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
            if (_trackToYouTubeId.TryGetValue(track.Id, out var cachedVid))
                return new PlaybackFallbackResult(ResolvedYouTubeVideoId: cachedVid, SourceLabel: "YT Music");

            if (YouTube.IsConnected)
            {
                try
                {
                    var query = $"{track.Title} {track.Artist}".Trim();
                    var search = await YouTube.SearchAsync(query, ct).ConfigureAwait(false);
                    var best = PickBestTrackMatch(track, search.Tracks);
                    if (best is not null && !string.IsNullOrWhiteSpace(best.Id))
                    {
                        _trackToYouTubeId[track.Id] = best.Id;
                        return new PlaybackFallbackResult(ResolvedYouTubeVideoId: best.Id, SourceLabel: "YT Music");
                    }
                }
                catch { }
            }
        }

        // 3) Free/Open Audius fallback (zero login, always available if YouTube fails/blocks)
        try
        {
            var query = $"{track.Title} {track.Artist}".Trim();
            var audiusResult = await Audius.SearchAsync(query, ct).ConfigureAwait(false);
            var bestAudius = PickBestTrackMatch(track, audiusResult.Tracks);
            if (bestAudius is not null && !string.IsNullOrWhiteSpace(bestAudius.DirectStreamUrl))
            {
                return new PlaybackFallbackResult(DirectStreamUrl: bestAudius.DirectStreamUrl, SourceLabel: "Audius · Fallback");
            }
        }
        catch { }

        return new PlaybackFallbackResult();
    }

    private IYtMusicClient ActiveSingle => _providers.TryGetValue(_prefs.ActiveSourceId, out var p) ? p : YouTube;

    public async Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.GetHomeFeedAsync(moodFilter, ct).ConfigureAwait(false);

        var ytTask = YouTube.GetHomeFeedAsync(moodFilter, ct);
        var spTask = Spotify.IsConnected
            ? Spotify.GetHomeFeedAsync(moodFilter, ct)
            : Task.FromResult<IReadOnlyList<HomeSection>>(Array.Empty<HomeSection>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);

        var ytSections = ytTask.Result;
        var spSections = spTask.Result;

        var ytQuick = ytSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.QuickPicksGrid)?.Tracks ?? Array.Empty<Track>();
        var spQuick = spSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.QuickPicksGrid)?.Tracks ?? Array.Empty<Track>();
        var mergedQuick = InterleaveDeduplicated(spQuick, ytQuick, 8);

        var ytPlaylists = ytSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.PlaylistCarousel)?.Playlists ?? Array.Empty<Playlist>();
        var spPlaylists = spSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.PlaylistCarousel)?.Playlists ?? Array.Empty<Playlist>();
        var customPls = CustomPlaylists.LoadAll();
        var mergedPlaylists = InterleavePlaylists(customPls, spPlaylists, ytPlaylists, 12);

        var ytTop = ytSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.RankedTrackList)?.Tracks ?? Array.Empty<Track>();
        var spTop = spSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.RankedTrackList)?.Tracks ?? Array.Empty<Track>();
        var mergedTop = InterleaveDeduplicated(spTop, ytTop, 8);

        var ytMixes = ytSections.FirstOrDefault(s => s.Layout == HomeSectionLayout.PersonalMixes)?.Playlists ?? Array.Empty<Playlist>();

        var quickSubtitle = Spotify.IsConnected && YouTube.IsConnected
            ? "Mistura do seu Spotify e YouTube Music"
            : (Spotify.IsConnected ? "Direto do seu Spotify" : "Direto do seu feed do YouTube Music");

        var topSubtitle = Spotify.IsConnected && YouTube.IsConnected
            ? "Seu ranking combinado do Spotify e YouTube Music"
            : "As faixas que mais tocaram na sua conta";

        return
        [
            new HomeSection
            {
                Id = "hub-quick-picks",
                Title = "Ouvir novamente",
                Subtitle = quickSubtitle,
                Layout = HomeSectionLayout.QuickPicksGrid,
                Tracks = mergedQuick
            },
            new HomeSection
            {
                Id = "hub-playlists",
                Title = "Playlists para você",
                Subtitle = "Suas playlists e recomendações num único lugar",
                Layout = HomeSectionLayout.PlaylistCarousel,
                Playlists = mergedPlaylists
            },
            new HomeSection
            {
                Id = "hub-most-played",
                Title = "Mais ouvidas",
                Subtitle = topSubtitle,
                Layout = HomeSectionLayout.RankedTrackList,
                Tracks = mergedTop
            },
            new HomeSection
            {
                Id = "hub-mixes",
                Title = "Mixes para você",
                Subtitle = "Combinações contínuas geradas pelo YouTube Music",
                Layout = HomeSectionLayout.PersonalMixes,
                Playlists = ytMixes.Take(8).ToList()
            }
        ];
    }

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        var custom = CustomPlaylists.LoadAll();

        if (!IsUnifiedMode)
        {
            var single = await ActiveSingle.GetUserPlaylistsAsync(ct).ConfigureAwait(false);
            return custom.Concat(single).ToList();
        }

        var ytTask = YouTube.GetUserPlaylistsAsync(ct);
        var spTask = Spotify.IsConnected
            ? Spotify.GetUserPlaylistsAsync(ct)
            : Task.FromResult<IReadOnlyList<Playlist>>(Array.Empty<Playlist>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);

        var merged = new List<Playlist>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pl in custom.Concat(ytTask.Result).Concat(spTask.Result))
        {
            if (seen.Add(pl.Id))
                merged.Add(pl);
        }

        return merged;
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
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
            return await ActiveSingle.GetMostPlayedAsync(ct).ConfigureAwait(false);

        var ytTask = YouTube.GetMostPlayedAsync(ct);
        var spTask = Spotify.IsConnected
            ? Spotify.GetMostPlayedAsync(ct)
            : Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);
        return InterleaveDeduplicated(spTask.Result, ytTask.Result, 40);
    }

    public async Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.GetLikedTracksAsync(ct).ConfigureAwait(false);

        var ytTask = YouTube.GetLikedTracksAsync(ct);
        var spTask = Spotify.IsConnected
            ? Spotify.GetLikedTracksAsync(ct)
            : Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);
        return InterleaveDeduplicated(spTask.Result, ytTask.Result, 80);
    }

    public async Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.GetHistoryTracksAsync(ct).ConfigureAwait(false);

        var ytTask = YouTube.GetHistoryTracksAsync(ct);
        var spTask = Spotify.IsConnected
            ? Spotify.GetHistoryTracksAsync(ct)
            : Task.FromResult<IReadOnlyList<Track>>(Array.Empty<Track>());

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);
        return InterleaveDeduplicated(spTask.Result, ytTask.Result, 60);
    }

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        if (!IsUnifiedMode)
            return await ActiveSingle.SearchAsync(query, ct).ConfigureAwait(false);

        var ytTask = YouTube.SearchAsync(query, ct);
        var spTask = Spotify.IsConnected
            ? Spotify.SearchAsync(query, ct)
            : Task.FromResult(new SearchResult(query, null, Array.Empty<Track>(), Array.Empty<Playlist>()));

        await Task.WhenAll(ytTask, spTask).ConfigureAwait(false);

        var tracks = InterleaveDeduplicated(ytTask.Result.Tracks, spTask.Result.Tracks, 24);
        var playlists = InterleavePlaylists(Array.Empty<Playlist>(), ytTask.Result.Playlists, spTask.Result.Playlists, 12);
        return new SearchResult(query, tracks.FirstOrDefault(), tracks, playlists);
    }

    public async Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default)
    {
        if (!IsUnifiedMode && ActiveSourceId is "local" or "audius")
            return await ActiveSingle.GetUpNextRadioAsync(seedTrack, ct).ConfigureAwait(false);

        // If the seed track came from Spotify or custom import, resolve its YouTube counterpart to seed endless Radio!
        Track effectiveSeed = seedTrack;
        if (seedTrack.SourceId != "youtube-music" || seedTrack.Id.StartsWith("sp:", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = await ResolvePlaybackFallbackAsync(seedTrack, skipYouTube: false, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(resolved.ResolvedYouTubeVideoId))
            {
                effectiveSeed = new Track
                {
                    Id = resolved.ResolvedYouTubeVideoId,
                    Title = seedTrack.Title,
                    Artist = seedTrack.Artist,
                    Album = seedTrack.Album,
                    Duration = seedTrack.Duration,
                    MoodTag = seedTrack.MoodTag,
                    SourceId = "youtube-music",
                    AccentHex = seedTrack.AccentHex,
                    CoverStartHex = seedTrack.CoverStartHex,
                    CoverEndHex = seedTrack.CoverEndHex,
                    Monogram = seedTrack.Monogram
                };
            }
        }

        var ytRadio = await YouTube.GetUpNextRadioAsync(effectiveSeed, ct).ConfigureAwait(false);
        if (ytRadio.Count > 0)
            return ytRadio;

        return await Audius.GetUpNextRadioAsync(seedTrack, ct).ConfigureAwait(false);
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

    private static Track? PickBestTrackMatch(Track target, IReadOnlyList<Track> candidates)
    {
        if (candidates.Count == 0)
            return null;

        var targetTitle = CleanForMatch(target.Title);
        var targetArtist = CleanForMatch(target.Artist.Split([',', '&', '•'], StringSplitOptions.TrimEntries)[0]);

        Track? best = null;
        int bestScore = int.MinValue;

        foreach (var c in candidates.Take(8))
        {
            var cTitle = CleanForMatch(c.Title);
            var cArtist = CleanForMatch(c.Artist);
            int score = 0;

            if (cTitle.Equals(targetTitle, StringComparison.OrdinalIgnoreCase)) score += 60;
            else if (cTitle.Contains(targetTitle, StringComparison.OrdinalIgnoreCase) || targetTitle.Contains(cTitle, StringComparison.OrdinalIgnoreCase)) score += 35;

            if (!string.IsNullOrEmpty(targetArtist) &&
                (cArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) || targetArtist.Contains(cArtist, StringComparison.OrdinalIgnoreCase)))
            {
                score += 40;
            }

            if (target.Duration > TimeSpan.Zero && c.Duration > TimeSpan.Zero)
            {
                var diffSec = Math.Abs((c.Duration - target.Duration).TotalSeconds);
                if (diffSec <= 6) score += 20;
                else if (diffSec <= 20) score += 8;
                else if (diffSec > 60) score -= 20;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }

        return bestScore >= 25 ? best : candidates[0];
    }

    private static string BuildTrackDedupeKey(Track t)
    {
        var primaryArtist = t.Artist.Split([',', '&', '•'], StringSplitOptions.TrimEntries)[0];
        return $"{CleanForMatch(t.Title)}|{CleanForMatch(primaryArtist)}";
    }

    private static string CleanForMatch(string text) =>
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
    }
}

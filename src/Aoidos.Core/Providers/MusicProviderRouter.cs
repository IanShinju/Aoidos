using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.YouTube;

namespace Aoidos.Core.Providers;

/// <summary>
/// Central multi-source provider registry & router.
/// Seamlessly switches between YouTube Music, Local Offline Library, and Audius (Free/Open)
/// without coupling the UI to any single streaming service.
/// </summary>
public sealed class MusicProviderRouter : IYtMusicClient, IDisposable
{
    private readonly UserPreferences _prefs;
    private readonly LocalPreferencesStore _prefsStore;
    private readonly Dictionary<string, IYtMusicClient> _providers;

    public MusicProviderRouter(UserPreferences prefs, LocalPreferencesStore prefsStore)
    {
        _prefs = prefs;
        _prefsStore = prefsStore;

        YouTube = new AdaptiveYtMusicClient();
        Local = new LocalMusicProvider(prefs);
        Audius = new AudiusMusicProvider();

        _providers = new Dictionary<string, IYtMusicClient>(StringComparer.OrdinalIgnoreCase)
        {
            ["youtube-music"] = YouTube,
            ["local"] = Local,
            ["audius"] = Audius
        };

        if (!_providers.ContainsKey(_prefs.ActiveSourceId))
            _prefs.ActiveSourceId = "youtube-music";
    }

    public AdaptiveYtMusicClient YouTube { get; }
    public LocalMusicProvider Local { get; }
    public AudiusMusicProvider Audius { get; }

    public string ActiveSourceId => _prefs.ActiveSourceId;

    public string ActiveSourceBadge => ActiveSourceId switch
    {
        "local" => "Biblioteca local",
        "audius" => "Audius · Grátis",
        _ => YouTube.AccountDisplayName
    };

    public bool IsActiveSourceReady => ActiveSourceId switch
    {
        "local" => true,
        "audius" => true,
        _ => YouTube.IsConnected
    };

    public void SelectSource(string sourceId)
    {
        if (!_providers.ContainsKey(sourceId))
            return;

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

    private IYtMusicClient Active => _providers.TryGetValue(_prefs.ActiveSourceId, out var p) ? p : YouTube;

    public Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default) =>
        Active.GetHomeFeedAsync(moodFilter, ct);

    public Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default) =>
        Active.GetUserPlaylistsAsync(ct);

    public Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default) =>
        Active.GetPlaylistByIdAsync(playlistId, ct);

    public Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default) =>
        Active.GetMostPlayedAsync(ct);

    public Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default) =>
        Active.GetLikedTracksAsync(ct);

    public Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default) =>
        Active.GetHistoryTracksAsync(ct);

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct = default) =>
        Active.SearchAsync(query, ct);

    public Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default) =>
        Active.GetUpNextRadioAsync(seedTrack, ct);

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default) =>
        Active.ToggleLikeAsync(trackId, ct);

    public void Dispose()
    {
        YouTube.Dispose();
        Audius.Dispose();
    }
}

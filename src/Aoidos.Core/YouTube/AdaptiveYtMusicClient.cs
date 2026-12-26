using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Services;

namespace Aoidos.Core.YouTube;

/// <summary>
/// Seamless facade: routes to real YouTube Music InnerTube API when the user has connected their account,
/// and falls back gracefully to curated offline mock data when disconnected.
/// </summary>
public sealed class AdaptiveYtMusicClient : IYtMusicClient, IDisposable
{
    private readonly LocalSessionStore _sessionStore;
    private readonly YtMusicInnerTubeClient _liveClient;
    private readonly MockYtMusicClient _mockClient;

    public AdaptiveYtMusicClient()
    {
        _sessionStore = new LocalSessionStore();
        var saved = _sessionStore.Load();
        _liveClient = new YtMusicInnerTubeClient(saved, _sessionStore);
        _mockClient = new MockYtMusicClient();
    }

    public bool IsConnected => _liveClient.IsConnected;
    public bool SessionExpiredOnStartup { get; private set; }
    public string AccountDisplayName => _liveClient.IsConnected
        ? (_liveClient.AccountName ?? "YouTube Music")
        : (SessionExpiredOnStartup ? "Reconectar YouTube" : "Fontes · Conectar");

    /// <summary>
    /// Verifies any saved session at startup so expired sessions never silently show logged-out charts.
    /// </summary>
    public async Task<bool> ValidateSavedSessionOnStartupAsync(CancellationToken ct = default)
    {
        var saved = _sessionStore.Load();
        if (saved is null || !saved.IsValid)
            return false;

        var check = await _liveClient.VerifyAndConnectAsync(saved, ct);
        if (check.Success)
        {
            SessionExpiredOnStartup = false;
            return true;
        }

        // Session was rotated/expired by Google — fall back cleanly instead of showing logged-out charts
        SessionExpiredOnStartup = true;
        _liveClient.SetSession(null);
        return false;
    }

    public async Task<AccountConnectResult> ReloadSavedSessionAsync(CancellationToken ct = default)
    {
        var saved = _sessionStore.Load();
        if (saved is null || !saved.IsValid)
            return new AccountConnectResult(false, null, "Nenhuma sessão salva foi encontrada.");

        var result = await _liveClient.VerifyAndConnectAsync(saved, ct);
        if (result.Success)
            SessionExpiredOnStartup = false;
        return result;
    }

    public async Task<AccountConnectResult> ConnectWithCookieAsync(string rawInput, CancellationToken ct = default)
    {
        var extracted = YouTubeAuthSession.ExtractCookieHeader(rawInput);
        var session = new YouTubeAuthSession { CookieHeader = extracted };
        var result = await _liveClient.VerifyAndConnectAsync(session, ct);
        if (result.Success)
            _sessionStore.Save(session);

        return result;
    }

    public void Disconnect()
    {
        _sessionStore.Clear();
        _liveClient.SetSession(null);
    }

    private IYtMusicClient Active => _liveClient.IsConnected ? _liveClient : _mockClient;

    public Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default) =>
        Active.GetHomeFeedAsync(moodFilter, ct);

    public bool HasMoreHomeSections => _liveClient.IsConnected && _liveClient.HasMoreHomeSections;

    public Task<IReadOnlyList<HomeSection>> GetMoreHomeSectionsAsync(CancellationToken ct = default) =>
        _liveClient.GetMoreHomeSectionsAsync(ct);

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

    /// <summary>Catalog songs only, without user uploads. Works signed out too.</summary>
    public Task<IReadOnlyList<Track>> SearchSongsAsync(string query, CancellationToken ct = default) =>
        _liveClient.SearchSongsAsync(query, ct);

    /// <summary>A longer radio from the signed-in account; empty when signed out.</summary>
    public Task<IReadOnlyList<Track>> GetRadioAsync(Track seedTrack, int maxTracks, CancellationToken ct = default) =>
        _liveClient.GetRadioAsync(seedTrack, maxTracks, ct);

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default) =>
        Active.ToggleLikeAsync(trackId, ct);

    public void Dispose() => _liveClient.Dispose();
}

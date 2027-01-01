using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Services;

namespace Aoidos.Core.YouTube;

/// <summary>
/// YouTube Music with the user's account when there is one. Signed out, search, radios, playlists and a general home
/// feed still work; only what belongs to an account comes back empty.
/// </summary>
public sealed class AdaptiveYtMusicClient : IYtMusicClient, IDisposable
{
    private readonly LocalSessionStore _sessionStore;
    private readonly YtMusicInnerTubeClient _liveClient;

    public AdaptiveYtMusicClient()
    {
        _sessionStore = new LocalSessionStore();
        var saved = _sessionStore.Load();
        _liveClient = new YtMusicInnerTubeClient(saved, _sessionStore);
    }

    public bool IsConnected => _liveClient.IsConnected;
    public bool SessionExpiredOnStartup { get; private set; }
    public string AccountDisplayName => _liveClient.IsConnected
        ? (_liveClient.AccountName ?? "YouTube Music")
        : (SessionExpiredOnStartup ? "Reconectar YouTube" : "Fontes · Conectar");

    /// <summary>
    /// Verifies any saved session at startup.
    /// If Google rotated short-lived __Secure-1PSIDTS/__Secure-3PSIDTS cookies while the app was closed or PC rebooted,
    /// transparently runs Aoidos.AuthHelper.exe --youtube-refresh off-screen against the persistent AuthProfile
    /// so the user never has to manually reconnect. Transient offline/unreachable states keep the saved session intact.
    /// </summary>
    public async Task<bool> ValidateSavedSessionOnStartupAsync(CancellationToken ct = default)
    {
        var saved = _sessionStore.Load();
        if (saved is null || !saved.IsValid)
            return false;

        var check = await _liveClient.VerifyAndConnectAsync(saved, ct).ConfigureAwait(false);
        if (check.Success)
        {
            SessionExpiredOnStartup = false;
            return true;
        }

        // Right after PC reboot, Wi-Fi/DNS may still be waking up — retry once before giving up, and keep session if offline
        if (check.Unreachable)
        {
            try { await Task.Delay(2500, ct).ConfigureAwait(false); } catch { }
            check = await _liveClient.VerifyAndConnectAsync(saved, ct).ConfigureAwait(false);
            if (check.Success)
            {
                SessionExpiredOnStartup = false;
                return true;
            }

            if (check.Unreachable)
                return false;
        }

        // Google rotated PSIDTS/SIDCC cookies — silently renew via AuthHelper using the persistent AuthProfile
        if (await AuthHelperRunner.RunSilentAsync("--youtube-refresh", TimeSpan.FromSeconds(18), ct).ConfigureAwait(false))
        {
            var refreshed = _sessionStore.Load();
            if (refreshed is { IsValid: true })
            {
                var recheck = await _liveClient.VerifyAndConnectAsync(refreshed, ct).ConfigureAwait(false);
                if (recheck.Success)
                {
                    SessionExpiredOnStartup = false;
                    return true;
                }
            }
        }

        // Persistent profile is genuinely signed out — fall back cleanly instead of showing logged-out charts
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

    public Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default) =>
        _liveClient.GetHomeFeedAsync(moodFilter, ct);

    public bool HasMoreHomeSections => _liveClient.HasMoreHomeSections;

    public Task<IReadOnlyList<HomeSection>> GetMoreHomeSectionsAsync(CancellationToken ct = default) =>
        _liveClient.GetMoreHomeSectionsAsync(ct);

    public Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default) =>
        _liveClient.GetUserPlaylistsAsync(ct);

    public Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default) =>
        _liveClient.GetPlaylistByIdAsync(playlistId, ct);

    public Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default) =>
        _liveClient.GetMostPlayedAsync(ct);

    public Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default) =>
        _liveClient.GetLikedTracksAsync(ct);

    public Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default) =>
        _liveClient.GetHistoryTracksAsync(ct);

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct = default) =>
        _liveClient.SearchAsync(query, ct);

    public Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default) =>
        _liveClient.GetUpNextRadioAsync(seedTrack, ct);

    /// <summary>Catalog songs only, without user uploads. Works signed out too.</summary>
    public Task<IReadOnlyList<Track>> SearchSongsAsync(string query, CancellationToken ct = default) =>
        _liveClient.SearchSongsAsync(query, ct);

    /// <summary>A radio with as many songs as asked, up to 50.</summary>
    public Task<IReadOnlyList<Track>> GetRadioAsync(Track seedTrack, int maxTracks, CancellationToken ct = default) =>
        _liveClient.GetRadioAsync(seedTrack, maxTracks, ct);

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default) =>
        _liveClient.ToggleLikeAsync(trackId, ct);

    public void Dispose() => _liveClient.Dispose();
}

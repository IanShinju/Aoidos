using Aoidos.Core.Models;

namespace Aoidos.Core.Interfaces;

public interface IYtMusicClient
{
    Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default);
    Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default);
    Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default);
    Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default);
    Task<SearchResult> SearchAsync(string query, CancellationToken ct = default);
    Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default);
    Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default);
}

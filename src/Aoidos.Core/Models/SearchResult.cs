namespace Aoidos.Core.Models;

public sealed record SearchResult(
    string Query,
    Track? TopTrack,
    IReadOnlyList<Track> Tracks,
    IReadOnlyList<Playlist> Playlists);

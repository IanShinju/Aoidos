namespace Aoidos.Core.Models;

public sealed record LyricsResult(
    string TrackId,
    string Source,
    bool IsSynced,
    IReadOnlyList<LyricLine> Lines);

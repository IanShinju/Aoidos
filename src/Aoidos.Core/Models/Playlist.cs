namespace Aoidos.Core.Models;

public sealed class Playlist
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Description { get; init; }
    public required string Category { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    public bool IsLikedCollection { get; init; }
    public string SourceId { get; init; } = "youtube-music";
    public required string AccentHex { get; init; }
    public required string CoverStartHex { get; init; }
    public required string CoverEndHex { get; init; }
    public required string Monogram { get; init; }
    public string? ArtworkUrl { get; init; }

    public int TrackCount => Tracks.Count;

    public string TotalDurationLabel
    {
        get
        {
            var total = TimeSpan.FromSeconds(Tracks.Sum(t => t.Duration.TotalSeconds));
            return total.TotalHours >= 1
                ? $"{(int)total.TotalHours}h {total.Minutes} min"
                : $"{Math.Max(1, (int)Math.Round(total.TotalMinutes))} min";
        }
    }
}

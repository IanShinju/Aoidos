namespace Aoidos.Core.Models;

public sealed class Track
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public required string Album { get; init; }
    public required TimeSpan Duration { get; init; }
    public int PlayCount { get; set; }
    public bool IsLiked { get; set; }
    public required string MoodTag { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? LocalFilePath { get; init; }
    public string? DirectStreamUrl { get; init; }
    public string SourceId { get; init; } = "youtube-music";
    public required string AccentHex { get; init; }
    public required string CoverStartHex { get; init; }
    public required string CoverEndHex { get; init; }
    public required string Monogram { get; init; }
    public string QualityLabel { get; init; } = "Opus 256k";

    public string DurationFormatted =>
        Duration <= TimeSpan.Zero ? string.Empty
        : Duration.TotalHours >= 1 ? Duration.ToString(@"h\:mm\:ss")
        : Duration.ToString(@"mm\:ss");
}

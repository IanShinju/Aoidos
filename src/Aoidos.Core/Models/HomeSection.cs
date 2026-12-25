namespace Aoidos.Core.Models;

public enum HomeSectionLayout
{
    QuickPicksGrid,
    PlaylistCarousel,
    RankedTrackList,
    PersonalMixes
}

public sealed class HomeSection
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public required HomeSectionLayout Layout { get; init; }
    public IReadOnlyList<Track> Tracks { get; init; } = Array.Empty<Track>();
    public IReadOnlyList<Playlist> Playlists { get; init; } = Array.Empty<Playlist>();
}

namespace Aoidos.Core.Models;

public enum HomeSectionLayout
{
    QuickPicksGrid,
    PlaylistCarousel,
    RankedTrackList,
    PersonalMixes
}

/// <summary>
/// One card in a home carousel: either a playlist/album or a single track.
/// </summary>
public sealed record HomeCard(Playlist? Playlist, Track? Track)
{
    public string Id => Playlist?.Id ?? Track?.Id ?? string.Empty;
}

public sealed class HomeSection
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public required HomeSectionLayout Layout { get; init; }
    public string SourceId { get; init; } = "aoidos";
    public IReadOnlyList<Track> Tracks { get; init; } = Array.Empty<Track>();
    public IReadOnlyList<Playlist> Playlists { get; init; } = Array.Empty<Playlist>();

    /// <summary>Mixed playlist/track cards in the order the service sent them.</summary>
    public IReadOnlyList<HomeCard> Cards { get; init; } = Array.Empty<HomeCard>();

    public bool HasContent => Tracks.Count > 0 || Playlists.Count > 0 || Cards.Count > 0;
}

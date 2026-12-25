namespace Aoidos.Core.Models;

/// <summary>
/// User preferences persisted locally (Phase 2+ writes to JSON in AppData).
/// </summary>
public sealed class UserPreferences
{
    /// <summary>
    /// When true, forces static album/single artwork instead of YouTube videos or animated canvas loops,
    /// saving CPU/GPU/RAM and keeping the listening experience calm.
    /// </summary>
    public bool PreferStaticAlbumArt { get; set; } = true;
}

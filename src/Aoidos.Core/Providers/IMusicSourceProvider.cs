using Aoidos.Core.Interfaces;

namespace Aoidos.Core.Providers;

/// <summary>
/// Community-extensible contract for pluggable music sources in Aoidos
/// (YouTube Music, Local Offline Library, Audius Free/Open, Navidrome, etc.).
/// </summary>
public interface IMusicSourceProvider : IYtMusicClient
{
    string ProviderId { get; }
    string DisplayName { get; }
    string Subtitle { get; }
    bool RequiresAccount { get; }
    bool IsReady { get; }
}

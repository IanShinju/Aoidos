namespace Aoidos.Core.Models;

/// <summary>Where the sound that is playing right now really comes from, which may not be the service the song was picked in.</summary>
public sealed record PlaybackSource(string SourceId, string Quality, string? VersionTitle = null)
{
    public string Name => SourceId switch
    {
        "youtube-music" => "YouTube",
        "audius" => "Audius",
        _ => "Arquivo local"
    };
}

namespace Aoidos.Core.Models;

public enum RepeatMode
{
    Off,
    All,
    One
}

public sealed record PlaybackSnapshot(
    Track? CurrentTrack,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    double Volume,
    bool IsMuted,
    bool IsShuffle,
    RepeatMode RepeatMode);

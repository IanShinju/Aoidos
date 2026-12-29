using Aoidos.Core.Models;

namespace Aoidos.Core.Interfaces;

public interface IAudioEngine : IDisposable
{
    Track? CurrentTrack { get; }
    bool IsPlaying { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    double Volume { get; }
    bool IsMuted { get; }
    PlaybackSource? Source { get; }

    /// <summary>True when the last song asked for could not be played.</summary>
    bool FailedToLoad { get; }

    event Action<Track?>? TrackChanged;
    event Action<bool>? PlaybackStateChanged;
    event Action<TimeSpan>? PositionChanged;
    event Action? TrackEnded;
    event Action<string?>? StatusChanged;
    event Action<PlaybackSource?>? SourceChanged;

    Task LoadAsync(Track track, CancellationToken ct = default);
    Task LoadAndPlayAsync(Track track, CancellationToken ct = default);
    Task PlayAsync(CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task TogglePlayPauseAsync(CancellationToken ct = default);
    Task SeekAsync(TimeSpan position, CancellationToken ct = default);
    void SetVolume(double volume);
    void SetMuted(bool muted);
    void ApplyEqualizer(EqualizerSettings settings);
    void PreloadTracks(IEnumerable<Track> tracks);

    /// <summary>Asks the system, so call it away from the UI thread.</summary>
    IReadOnlyList<AudioOutputDevice> GetOutputDevices();

    /// <param name="deviceId">Null follows the system's default device.</param>
    Task SetOutputDeviceAsync(string? deviceId);
}

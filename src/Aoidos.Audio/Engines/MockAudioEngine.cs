using System.Diagnostics;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Audio.Engines;

/// <summary>
/// Stopwatch-accurate lightweight mock engine for Phase 1.
/// Runs a 10 Hz timer strictly while playing (zero idle CPU wakeups when paused).
/// Phase 3 swaps this implementation for native libmpv without changing UI contracts.
/// </summary>
public sealed class MockAudioEngine : IAudioEngine
{
    private readonly object _sync = new();
    private readonly Stopwatch _stopwatch = new();
    private System.Timers.Timer? _timer;
    private TimeSpan _basePosition = TimeSpan.Zero;
    private bool _isPlaying;
    private bool _isMuted;
    private double _volume = 0.78;
    private bool _disposed;

    public Track? CurrentTrack { get; private set; }
    public bool IsPlaying => _isPlaying;
    public TimeSpan Duration => CurrentTrack?.Duration ?? TimeSpan.Zero;
    public double Volume => _volume;
    public bool IsMuted => _isMuted;
    public PlaybackSource? Source => null;
    public bool FailedToLoad => false;

    public TimeSpan Position
    {
        get
        {
            lock (_sync)
            {
                var pos = _isPlaying ? _basePosition + _stopwatch.Elapsed : _basePosition;
                if (Duration > TimeSpan.Zero && pos > Duration)
                    return Duration;
                return pos < TimeSpan.Zero ? TimeSpan.Zero : pos;
            }
        }
    }

    public event Action<Track?>? TrackChanged;
    public event Action<bool>? PlaybackStateChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action? TrackEnded;
    public event Action<string?>? StatusChanged;
    public event Action<PlaybackSource?>? SourceChanged { add { } remove { } }

    public Task LoadAsync(Track track, CancellationToken ct = default)
    {
        lock (_sync)
        {
            StopTimerLocked();
            _stopwatch.Reset();
            _basePosition = TimeSpan.Zero;
            _isPlaying = false;
            CurrentTrack = track;
        }

        TrackChanged?.Invoke(track);
        StatusChanged?.Invoke(null);
        PlaybackStateChanged?.Invoke(false);
        PositionChanged?.Invoke(TimeSpan.Zero);
        return Task.CompletedTask;
    }

    public async Task LoadAndPlayAsync(Track track, CancellationToken ct = default)
    {
        await LoadAsync(track, ct);
        await PlayAsync(ct);
    }

    public Task PlayAsync(CancellationToken ct = default)
    {
        bool changed = false;
        lock (_sync)
        {
            if (CurrentTrack is null || _isPlaying)
                return Task.CompletedTask;

            if (_basePosition >= Duration && Duration > TimeSpan.Zero)
                _basePosition = TimeSpan.Zero;

            _stopwatch.Restart();
            _isPlaying = true;
            StartTimerLocked();
            changed = true;
        }

        if (changed)
            PlaybackStateChanged?.Invoke(true);

        return Task.CompletedTask;
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        bool changed = false;
        TimeSpan currentPos;
        lock (_sync)
        {
            if (!_isPlaying)
                return Task.CompletedTask;

            _basePosition += _stopwatch.Elapsed;
            _stopwatch.Reset();
            _isPlaying = false;
            StopTimerLocked();
            currentPos = _basePosition;
            changed = true;
        }

        if (changed)
        {
            PositionChanged?.Invoke(currentPos);
            PlaybackStateChanged?.Invoke(false);
        }

        return Task.CompletedTask;
    }

    public Task TogglePlayPauseAsync(CancellationToken ct = default) =>
        _isPlaying ? PauseAsync(ct) : PlayAsync(ct);

    public Task SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        TimeSpan clamped;
        lock (_sync)
        {
            if (CurrentTrack is null)
                return Task.CompletedTask;

            clamped = position < TimeSpan.Zero
                ? TimeSpan.Zero
                : (position > Duration ? Duration : position);

            _basePosition = clamped;
            if (_isPlaying)
                _stopwatch.Restart();
            else
                _stopwatch.Reset();
        }

        PositionChanged?.Invoke(clamped);
        return Task.CompletedTask;
    }

    public void SetVolume(double volume)
    {
        _volume = Math.Clamp(volume, 0.0, 1.0);
        if (_volume > 0 && _isMuted)
            _isMuted = false;
    }

    public IReadOnlyList<AudioOutputDevice> GetOutputDevices() => [];

    public Task SetOutputDeviceAsync(string? deviceId) => Task.CompletedTask;

    public void SetMuted(bool muted)
    {
        _isMuted = muted;
    }

    public void ApplyEqualizer(EqualizerSettings settings)
    {
    }

    public void PreloadTracks(IEnumerable<Track> tracks)
    {
    }

    private void StartTimerLocked()
    {
        if (_timer is null)
        {
            _timer = new System.Timers.Timer(100) { AutoReset = true };
            _timer.Elapsed += OnTimerTick;
        }

        _timer.Start();
    }

    private void StopTimerLocked()
    {
        _timer?.Stop();
    }

    private void OnTimerTick(object? sender, System.Timers.ElapsedEventArgs e)
    {
        if (_disposed)
            return;

        TimeSpan pos;
        bool ended = false;
        lock (_sync)
        {
            if (!_isPlaying || CurrentTrack is null)
                return;

            pos = _basePosition + _stopwatch.Elapsed;
            if (Duration > TimeSpan.Zero && pos >= Duration)
            {
                pos = Duration;
                _basePosition = Duration;
                _stopwatch.Reset();
                _isPlaying = false;
                StopTimerLocked();
                ended = true;
            }
        }

        PositionChanged?.Invoke(pos);

        if (ended)
        {
            PlaybackStateChanged?.Invoke(false);
            TrackEnded?.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        lock (_sync)
        {
            if (_timer is not null)
            {
                _timer.Stop();
                _timer.Elapsed -= OnTimerTick;
                _timer.Dispose();
                _timer = null;
            }
        }
    }
}

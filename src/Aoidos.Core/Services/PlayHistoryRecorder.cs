using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Counts a play once 30 seconds, or half of a shorter song, have really been heard.
/// Skipped songs and jumps along the seek bar do not count.
/// </summary>
public sealed class PlayHistoryRecorder : IDisposable
{
    private static readonly TimeSpan EnoughToCount = TimeSpan.FromSeconds(30);

    // Position updates come a few times per second; anything larger is a seek
    private static readonly TimeSpan LargestStep = TimeSpan.FromSeconds(3);

    private readonly IAudioEngine _engine;
    private readonly PlayHistoryStore _store;
    private readonly Func<bool> _isEnabled;
    private readonly object _lock = new();
    private Track? _track;
    private TimeSpan _lastPosition;
    private TimeSpan _heard;
    private bool _isCounted;

    public PlayHistoryRecorder(IAudioEngine engine, PlayHistoryStore store, Func<bool> isEnabled)
    {
        _engine = engine;
        _store = store;
        _isEnabled = isEnabled;
        _engine.TrackChanged += OnTrackChanged;
        _engine.PositionChanged += OnPositionChanged;
    }

    private void OnTrackChanged(Track? track)
    {
        lock (_lock)
        {
            _track = track;
            _lastPosition = _heard = TimeSpan.Zero;
            _isCounted = false;
        }
    }

    private void OnPositionChanged(TimeSpan position)
    {
        Track track;
        lock (_lock)
        {
            var step = position - _lastPosition;
            _lastPosition = position;
            if (_track is null || _isCounted || step <= TimeSpan.Zero || step > LargestStep)
                return;

            _heard += step;
            if (_heard < TimeNeeded(_track))
                return;

            _isCounted = true;
            track = _track;
        }

        var isDemoTrack = track.Id.StartsWith("trk-", StringComparison.OrdinalIgnoreCase);
        if (!isDemoTrack && _isEnabled())
            _store.Record(track, _engine.Duration);
    }

    private TimeSpan TimeNeeded(Track track)
    {
        var duration = track.Duration > TimeSpan.Zero ? track.Duration : _engine.Duration;
        var half = duration / 2;
        return half > TimeSpan.Zero && half < EnoughToCount ? half : EnoughToCount;
    }

    public void Dispose()
    {
        _engine.TrackChanged -= OnTrackChanged;
        _engine.PositionChanged -= OnPositionChanged;
    }
}

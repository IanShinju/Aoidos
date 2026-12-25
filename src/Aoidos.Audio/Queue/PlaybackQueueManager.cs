using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Audio.Queue;

public sealed class PlaybackQueueManager : IDisposable
{
    private readonly IAudioEngine _engine;
    private readonly List<Track> _queue = [];
    private int _currentIndex = -1;

    public PlaybackQueueManager(IAudioEngine engine)
    {
        _engine = engine;
        _engine.TrackEnded += OnTrackEnded;
    }

    public IReadOnlyList<Track> Queue => _queue;
    public int CurrentIndex => _currentIndex;
    public Track? CurrentTrack => _currentIndex >= 0 && _currentIndex < _queue.Count ? _queue[_currentIndex] : null;
    public bool IsShuffle { get; private set; }
    public RepeatMode RepeatMode { get; private set; } = RepeatMode.Off;

    public event Action? QueueChanged;

    public async Task LoadInitialQueueAsync(IReadOnlyList<Track> tracks, int startIndex = 0, bool autoPlay = false, CancellationToken ct = default)
    {
        _queue.Clear();
        _queue.AddRange(tracks);

        if (_queue.Count == 0)
        {
            _currentIndex = -1;
            QueueChanged?.Invoke();
            return;
        }

        _currentIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
        QueueChanged?.Invoke();

        if (autoPlay)
            await _engine.LoadAndPlayAsync(_queue[_currentIndex], ct);
        else
            await _engine.LoadAsync(_queue[_currentIndex], ct);

        // Background-preload current + next 2 tracks locally so playback is instant
        _engine.PreloadTracks(_queue.Skip(_currentIndex).Take(3));
    }

    public async Task PlayTrackAsync(Track track, IReadOnlyList<Track>? contextTracks = null, CancellationToken ct = default)
    {
        if (contextTracks is { Count: > 0 })
        {
            _queue.Clear();
            _queue.AddRange(contextTracks);
            _currentIndex = _queue.FindIndex(t => t.Id == track.Id);
            if (_currentIndex < 0)
            {
                _queue.Insert(0, track);
                _currentIndex = 0;
            }
        }
        else
        {
            var existingIdx = _queue.FindIndex(t => t.Id == track.Id);
            if (existingIdx >= 0)
            {
                _currentIndex = existingIdx;
            }
            else
            {
                _queue.Insert(Math.Max(0, _currentIndex + 1), track);
                _currentIndex = Math.Max(0, _currentIndex + 1);
            }
        }

        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(track, ct);

        // Background-preload next 2 upcoming tracks in queue
        if (_currentIndex >= 0)
            _engine.PreloadTracks(_queue.Skip(_currentIndex + 1).Take(2));
    }

    public async Task PlayPlaylistAsync(Playlist playlist, bool shuffle = false, CancellationToken ct = default)
    {
        if (playlist.Tracks.Count == 0)
            return;

        IsShuffle = shuffle;
        var list = playlist.Tracks.ToList();
        if (shuffle)
            ShuffleList(list);

        await LoadInitialQueueAsync(list, 0, autoPlay: true, ct);
    }

    public async Task JumpToIndexAsync(int index, CancellationToken ct = default)
    {
        if (index < 0 || index >= _queue.Count)
            return;

        _currentIndex = index;
        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(_queue[_currentIndex], ct);
    }

    public async Task NextAsync(CancellationToken ct = default)
    {
        if (_queue.Count == 0)
            return;

        if (RepeatMode == RepeatMode.One && CurrentTrack is not null)
        {
            await _engine.SeekAsync(TimeSpan.Zero, ct);
            await _engine.PlayAsync(ct);
            return;
        }

        int nextIndex;
        if (IsShuffle && _queue.Count > 1)
        {
            do
            {
                nextIndex = Random.Shared.Next(_queue.Count);
            } while (nextIndex == _currentIndex);
        }
        else
        {
            nextIndex = _currentIndex + 1;
            if (nextIndex >= _queue.Count)
            {
                if (RepeatMode == RepeatMode.All)
                    nextIndex = 0;
                else
                    return;
            }
        }

        _currentIndex = nextIndex;
        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(_queue[_currentIndex], ct);
        _engine.PreloadTracks(_queue.Skip(_currentIndex + 1).Take(2));
    }

    public async Task PreviousAsync(CancellationToken ct = default)
    {
        if (_queue.Count == 0)
            return;

        if (_engine.Position.TotalSeconds > 3.5)
        {
            await _engine.SeekAsync(TimeSpan.Zero, ct);
            return;
        }

        var prevIndex = _currentIndex - 1;
        if (prevIndex < 0)
            prevIndex = RepeatMode == RepeatMode.All ? _queue.Count - 1 : 0;

        _currentIndex = prevIndex;
        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(_queue[_currentIndex], ct);
    }

    public void ToggleShuffle()
    {
        IsShuffle = !IsShuffle;
        QueueChanged?.Invoke();
    }

    public void CycleRepeatMode()
    {
        RepeatMode = RepeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        QueueChanged?.Invoke();
    }

    public IReadOnlyList<(int Index, Track Track)> GetUpNext()
    {
        if (_queue.Count == 0 || _currentIndex < 0)
            return Array.Empty<(int, Track)>();

        var result = new List<(int, Track)>();
        for (int i = _currentIndex + 1; i < _queue.Count; i++)
            result.Add((i, _queue[i]));
        return result;
    }

    private async void OnTrackEnded()
    {
        try
        {
            await NextAsync();
        }
        catch
        {
            // Keep audio callback resilient
        }
    }

    private static void ShuffleList<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    public void Dispose()
    {
        _engine.TrackEnded -= OnTrackEnded;
    }
}

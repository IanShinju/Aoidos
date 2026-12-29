using System.Diagnostics;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Audio.Queue;

public sealed class PlaybackQueueManager : IDisposable
{
    private readonly IAudioEngine _engine;
    private readonly Func<Track, CancellationToken, Task<IReadOnlyList<Track>>>? _radioFetcher;
    private readonly List<Track> _queue = [];
    private readonly object _queueLock = new();
    private readonly SemaphoreSlim _refillLock = new(1, 1);
    private int _currentIndex = -1;

    public PlaybackQueueManager(
        IAudioEngine engine,
        Func<Track, CancellationToken, Task<IReadOnlyList<Track>>>? radioFetcher = null,
        bool autoplayEnabled = true)
    {
        _engine = engine;
        _radioFetcher = radioFetcher;
        AutoplayEnabled = autoplayEnabled;
        _engine.TrackEnded += OnTrackEnded;
    }

    public IReadOnlyList<Track> Queue
    {
        get { lock (_queueLock) return _queue.ToList(); }
    }

    public int CurrentIndex => _currentIndex;

    public Track? CurrentTrack
    {
        get
        {
            lock (_queueLock)
                return _currentIndex >= 0 && _currentIndex < _queue.Count ? _queue[_currentIndex] : null;
        }
    }

    public bool IsShuffle { get; private set; }
    public RepeatMode RepeatMode { get; private set; } = RepeatMode.Off;
    public bool AutoplayEnabled { get; set; }

    public event Action? QueueChanged;

    public async Task LoadInitialQueueAsync(IReadOnlyList<Track> tracks, int startIndex = 0, bool autoPlay = false, CancellationToken ct = default)
    {
        Track? firstTrack;
        IReadOnlyList<Track> toPreload;

        lock (_queueLock)
        {
            _queue.Clear();
            _queue.AddRange(tracks);

            if (_queue.Count == 0)
            {
                _currentIndex = -1;
                firstTrack = null;
                toPreload = Array.Empty<Track>();
            }
            else
            {
                _currentIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
                firstTrack = _queue[_currentIndex];
                toPreload = _queue.Skip(_currentIndex).Take(3).ToList();
            }
        }

        QueueChanged?.Invoke();

        if (firstTrack is null)
            return;

        if (autoPlay)
            await _engine.LoadAndPlayAsync(firstTrack, ct);
        else
            await _engine.LoadAsync(firstTrack, ct);

        _engine.PreloadTracks(toPreload);
        TriggerRadioRefillIfLow(firstTrack);
    }

    public async Task PlayTrackAsync(
        Track track,
        IReadOnlyList<Track>? contextTracks = null,
        bool startRadio = false,
        CancellationToken ct = default)
    {
        IReadOnlyList<Track> upcomingPreload;

        lock (_queueLock)
        {
            if (startRadio)
            {
                // Seed a fresh personalized Radio queue starting with the clicked track (like YTM Quick Picks)
                _queue.Clear();
                _queue.Add(track);
                _currentIndex = 0;
            }
            else if (contextTracks is { Count: > 0 })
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
                    var insertAt = Math.Clamp(_currentIndex + 1, 0, _queue.Count);
                    _queue.Insert(insertAt, track);
                    _currentIndex = insertAt;
                }
            }

            upcomingPreload = _queue.Skip(_currentIndex + 1).Take(2).ToList();
        }

        QueueChanged?.Invoke();

        // Start fetching personalized Radio tracks immediately in parallel while this song loads/plays!
        if (startRadio)
            _ = RefillRadioAsync(track);
        else
            TriggerRadioRefillIfLow(track);

        await _engine.LoadAndPlayAsync(track, ct);

        if (upcomingPreload.Count > 0)
            _engine.PreloadTracks(upcomingPreload);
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
        Track target;
        IReadOnlyList<Track> upcoming;

        lock (_queueLock)
        {
            if (index < 0 || index >= _queue.Count)
                return;

            _currentIndex = index;
            target = _queue[_currentIndex];
            upcoming = _queue.Skip(_currentIndex + 1).Take(2).ToList();
        }

        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(target, ct);

        if (upcoming.Count > 0)
            _engine.PreloadTracks(upcoming);

        TriggerRadioRefillIfLow(target);
    }

    public async Task NextAsync(CancellationToken ct = default)
    {
        Track? current = CurrentTrack;
        if (current is null)
            return;

        if (RepeatMode == RepeatMode.One)
        {
            await _engine.SeekAsync(TimeSpan.Zero, ct);
            await _engine.PlayAsync(ct);
            return;
        }

        Track? nextTrack = TryAdvanceIndex();

        // Queue reached the end -> fetch fresh Radio tracks so music NEVER stops!
        if (nextTrack is null && AutoplayEnabled && _radioFetcher is not null)
        {
            var added = await RefillRadioAsync(current, ct);
            if (added > 0)
                nextTrack = TryAdvanceIndex();
        }

        if (nextTrack is null)
            return;

        IReadOnlyList<Track> upcoming;
        lock (_queueLock)
            upcoming = _queue.Skip(_currentIndex + 1).Take(2).ToList();

        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(nextTrack, ct);

        if (upcoming.Count > 0)
            _engine.PreloadTracks(upcoming);

        TriggerRadioRefillIfLow(nextTrack);
    }

    public async Task PreviousAsync(CancellationToken ct = default)
    {
        if (_engine.Position.TotalSeconds > 3.5)
        {
            await _engine.SeekAsync(TimeSpan.Zero, ct);
            return;
        }

        Track? prevTrack;
        lock (_queueLock)
        {
            if (_queue.Count == 0)
                return;

            var prevIndex = _currentIndex - 1;
            if (prevIndex < 0)
                prevIndex = RepeatMode == RepeatMode.All ? _queue.Count - 1 : 0;

            _currentIndex = prevIndex;
            prevTrack = _queue[_currentIndex];
        }

        QueueChanged?.Invoke();
        await _engine.LoadAndPlayAsync(prevTrack, ct);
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
        lock (_queueLock)
        {
            if (_queue.Count == 0 || _currentIndex < 0)
                return Array.Empty<(int, Track)>();

            var result = new List<(int, Track)>();
            for (int i = _currentIndex + 1; i < _queue.Count; i++)
                result.Add((i, _queue[i]));
            return result;
        }
    }

    private Track? TryAdvanceIndex()
    {
        lock (_queueLock)
        {
            if (_queue.Count == 0)
                return null;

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
                        return null;
                }
            }

            _currentIndex = nextIndex;
            return _queue[_currentIndex];
        }
    }

    private void TriggerRadioRefillIfLow(Track seed)
    {
        if (!AutoplayEnabled || _radioFetcher is null)
            return;

        int remaining;
        lock (_queueLock)
            remaining = _queue.Count - (_currentIndex + 1);

        if (remaining <= 3)
            _ = RefillRadioAsync(seed);
    }

    private async Task<int> RefillRadioAsync(Track seed, CancellationToken ct = default)
    {
        if (_radioFetcher is null)
            return 0;

        if (!await _refillLock.WaitAsync(0, ct).ConfigureAwait(false))
            return 0;

        try
        {
            var radioTracks = await _radioFetcher(seed, ct).ConfigureAwait(false);
            if (radioTracks.Count == 0)
                return 0;

            var newlyAdded = new List<Track>();
            IReadOnlyList<Track> toPreload;

            lock (_queueLock)
            {
                var existingIds = new HashSet<string>(_queue.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var rt in radioTracks)
                {
                    if (existingIds.Add(rt.Id))
                    {
                        _queue.Add(rt);
                        newlyAdded.Add(rt);
                    }
                }

                // Keep queue history bounded to avoid unbounded growth in long sessions
                if (_queue.Count > 120 && _currentIndex > 40)
                {
                    int trim = _currentIndex - 20;
                    _queue.RemoveRange(0, trim);
                    _currentIndex -= trim;
                }

                toPreload = _queue.Skip(_currentIndex + 1).Take(2).ToList();
            }

            if (newlyAdded.Count > 0)
            {
                QueueChanged?.Invoke();
                if (toPreload.Count > 0)
                    _engine.PreloadTracks(toPreload);
            }

            return newlyAdded.Count;
        }
        catch
        {
            return 0;
        }
        finally
        {
            _refillLock.Release();
        }
    }

    private const int MaxSkips = 10;
    private static readonly TimeSpan MaxSilence = TimeSpan.FromSeconds(30);

    private async void OnTrackEnded()
    {
        try
        {
            await NextAsync();

            // One song that will not play must not end the music. When YouTube is out, this reaches the ones already on this PC.
            var searching = Stopwatch.StartNew();
            for (int skips = 0; _engine.FailedToLoad && skips < MaxSkips && searching.Elapsed < MaxSilence; skips++)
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
        _refillLock.Dispose();
    }
}

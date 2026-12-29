using Aoidos.Audio.Queue;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class PlayerBarViewModel : ViewModelBase, IDisposable
{
    private readonly IAudioEngine _engine;
    private readonly PlaybackQueueManager _queue;
    private readonly Func<Track, Task> _onToggleLike;
    private readonly Action _onToggleLyrics;
    private readonly Action _onToggleQueue;
    private readonly Action _onToggleEqualizer;
    private readonly Action _onToggleMiniPlayer;
    private readonly Action _onToggleFlow;
    private readonly DispatcherTimer _ramTimer;
    private bool _isSeeking;
    private bool _isUiVisible = true;
    private int _lastElapsedWholeSeconds = -1;

    public PlayerBarViewModel(
        IAudioEngine engine,
        PlaybackQueueManager queue,
        Func<Track, Task> onToggleLike,
        Action onToggleLyrics,
        Action onToggleQueue,
        Action onToggleEqualizer,
        Action onToggleMiniPlayer,
        Action onToggleFlow)
    {
        _engine = engine;
        _queue = queue;
        _onToggleLike = onToggleLike;
        _onToggleLyrics = onToggleLyrics;
        _onToggleQueue = onToggleQueue;
        _onToggleEqualizer = onToggleEqualizer;
        _onToggleMiniPlayer = onToggleMiniPlayer;
        _onToggleFlow = onToggleFlow;

        _volume = engine.Volume * 100.0;
        _isMuted = engine.IsMuted;

        _engine.TrackChanged += OnEngineTrackChanged;
        _engine.PlaybackStateChanged += OnEnginePlaybackStateChanged;
        _engine.PositionChanged += OnEnginePositionChanged;
        _engine.StatusChanged += OnEngineStatusChanged;
        _engine.SourceChanged += OnEngineSourceChanged;
        _queue.QueueChanged += OnQueueChanged;

        UpdateRamLabel();
        _ramTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _ramTimer.Tick += (_, _) => UpdateRamLabel();
        _ramTimer.Start();
    }

    [ObservableProperty]
    private Track? _currentTrack;

    [ObservableProperty]
    private bool _hasTrack;

    [ObservableProperty]
    private string _trackTitle = "Aoidos";

    [ObservableProperty]
    private string _trackArtist = "Nenhuma faixa tocando";

    [ObservableProperty]
    private string? _coverImageUrl;

    [ObservableProperty]
    private string _coverStartHex = "#2B323D";

    [ObservableProperty]
    private string _coverEndHex = "#101318";

    [ObservableProperty]
    private string _coverMonogram = "AO";

    /// <summary>Where the sound really comes from; null while nothing is playing or the song is still loading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceLabel))]
    [NotifyPropertyChangedFor(nameof(SourceTooltip))]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    [NotifyPropertyChangedFor(nameof(ShowSource))]
    [NotifyPropertyChangedFor(nameof(IsFromYouTube))]
    [NotifyPropertyChangedFor(nameof(IsFromAudius))]
    [NotifyPropertyChangedFor(nameof(IsFromLocalFile))]
    private PlaybackSource? _source;

    public string SourceLabel => Source is null ? string.Empty : $"{Source.Name} · {Source.Quality}";
    public bool HasSource => Source is not null;
    public bool ShowSource => HasSource && string.IsNullOrEmpty(AudioStatusText);
    public bool IsFromYouTube => Source?.SourceId == "youtube-music";
    public bool IsFromAudius => Source?.SourceId == "audius";
    public bool IsFromLocalFile => Source?.SourceId == "local";

    public string? SourceTooltip => Source switch
    {
        null => null,
        { VersionTitle: { } version } => $"Tocando do {Source.Name}\nVersão encontrada: {version}",
        _ => $"Tocando de: {Source.Name}"
    };

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isLiked;

    [ObservableProperty]
    private double _positionSeconds;

    [ObservableProperty]
    private double _durationSeconds = 1;

    [ObservableProperty]
    private string _elapsedLabel = "00:00";

    [ObservableProperty]
    private string _durationLabel = "00:00";

    [ObservableProperty]
    private double _volume;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isShuffle;

    [ObservableProperty]
    private string _shuffleTooltip = "Ordem aleatória: desativada";

    [ObservableProperty]
    private RepeatMode _repeatMode;

    [ObservableProperty]
    private bool _isRepeatActive;

    [ObservableProperty]
    private bool _isRepeatOne;

    [ObservableProperty]
    private string _repeatTooltip = "Repetir: desativado";

    [ObservableProperty]
    private bool _isLyricsActive = true;

    [ObservableProperty]
    private bool _isQueueActive;

    [ObservableProperty]
    private bool _isEqualizerActive;

    [ObservableProperty]
    private string _memoryUsageLabel = "— MB";

    [ObservableProperty]
    private string _memoryTooltip = "Consumo real de RAM do processo nativo Aoidos";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSource))]
    private string? _audioStatusText;

    partial void OnVolumeChanged(double value)
    {
        _engine.SetVolume(value / 100.0);
        if (value > 0 && IsMuted)
            IsMuted = false;
    }

    public void BeginSeek()
    {
        _isSeeking = true;
    }

    public void UpdateSeekPreview(double seconds)
    {
        PositionSeconds = seconds;
        ElapsedLabel = FormatTime(TimeSpan.FromSeconds(seconds));
    }

    public async Task EndSeekAsync(double seconds)
    {
        _isSeeking = false;
        PositionSeconds = seconds;
        ElapsedLabel = FormatTime(TimeSpan.FromSeconds(seconds));
        await _engine.SeekAsync(TimeSpan.FromSeconds(seconds));
    }

    public void SyncLikedState(string trackId, bool liked)
    {
        if (CurrentTrack?.Id == trackId)
            IsLiked = liked;
    }

    public void SyncRightPanelState(bool isOpen, bool isQueueTab)
    {
        IsLyricsActive = isOpen && !isQueueTab;
        IsQueueActive = isOpen && isQueueTab;
    }

    [RelayCommand]
    private Task TogglePlayPauseAsync() => _engine.TogglePlayPauseAsync();

    [RelayCommand]
    private Task NextAsync() => _queue.NextAsync();

    [RelayCommand]
    private Task PreviousAsync() => _queue.PreviousAsync();

    [RelayCommand]
    private async Task ToggleLikeAsync()
    {
        if (CurrentTrack is not null)
            await _onToggleLike(CurrentTrack);
    }

    [RelayCommand]
    private void ToggleShuffle() => _queue.ToggleShuffle();

    [RelayCommand]
    private void CycleRepeat() => _queue.CycleRepeatMode();

    [RelayCommand]
    private void ToggleMute()
    {
        IsMuted = !IsMuted;
        _engine.SetMuted(IsMuted);
    }

    [RelayCommand]
    private void ToggleLyrics() => _onToggleLyrics();

    [RelayCommand]
    private void ToggleQueue() => _onToggleQueue();

    [RelayCommand]
    private void ToggleEqualizer() => _onToggleEqualizer();

    [RelayCommand]
    private void ToggleMiniPlayer() => _onToggleMiniPlayer();

    [RelayCommand]
    private void ToggleFlow() => _onToggleFlow();

    private void OnEngineTrackChanged(Track? track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            CurrentTrack = track;
            HasTrack = track is not null;
            if (track is null)
            {
                TrackTitle = "Aoidos";
                TrackArtist = "Nenhuma faixa tocando";
                PositionSeconds = 0;
                DurationSeconds = 1;
                ElapsedLabel = "00:00";
                DurationLabel = "00:00";
                return;
            }

            TrackTitle = track.Title;
            TrackArtist = track.Artist;
            CoverImageUrl = track.ArtworkUrl;
            CoverStartHex = track.CoverStartHex;
            CoverEndHex = track.CoverEndHex;
            CoverMonogram = track.Monogram;
            IsLiked = track.IsLiked;
            var effectiveDuration = _engine.Duration > TimeSpan.Zero ? _engine.Duration : track.Duration;
            DurationSeconds = Math.Max(1, effectiveDuration.TotalSeconds);
            DurationLabel = FormatTime(effectiveDuration);
            PositionSeconds = 0;
            ElapsedLabel = "00:00";
        });
    }

    private void OnEnginePlaybackStateChanged(bool playing)
    {
        Dispatcher.UIThread.Post(() => IsPlaying = playing);
    }

    public void SetUiVisible(bool visible)
    {
        _isUiVisible = visible;
        if (visible)
        {
            var pos = _engine.Position;
            PositionSeconds = pos.TotalSeconds;
            _lastElapsedWholeSeconds = (int)pos.TotalSeconds;
            ElapsedLabel = FormatTime(pos);
            UpdateRamLabel();
            if (!_ramTimer.IsEnabled)
                _ramTimer.Start();
        }
        else
        {
            _ramTimer.Stop();
        }
    }

    private void OnEnginePositionChanged(TimeSpan pos)
    {
        if (_isSeeking || !_isUiVisible)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_isSeeking || !_isUiVisible)
                return;

            PositionSeconds = pos.TotalSeconds;
            var wholeSeconds = (int)pos.TotalSeconds;
            if (wholeSeconds != _lastElapsedWholeSeconds)
            {
                _lastElapsedWholeSeconds = wholeSeconds;
                ElapsedLabel = FormatTime(pos);
            }
        });
    }

    private void OnEngineStatusChanged(string? status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AudioStatusText = status;
        });
    }

    private void OnEngineSourceChanged(PlaybackSource? source)
    {
        Dispatcher.UIThread.Post(() => Source = source);

        // Finding, decoding and drawing a new song leaves a lot behind, and Linux does not reclaim it by itself
        if (source is not null && OperatingSystem.IsLinux())
            MemoryTrimmer.ScheduleTrim(5000);
    }

    private void OnQueueChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            IsShuffle = _queue.IsShuffle;
            ShuffleTooltip = IsShuffle ? "Ordem aleatória: ativada" : "Ordem aleatória: desativada";
            RepeatMode = _queue.RepeatMode;
            IsRepeatActive = RepeatMode != RepeatMode.Off;
            IsRepeatOne = RepeatMode == RepeatMode.One;
            RepeatTooltip = RepeatMode switch
            {
                RepeatMode.All => "Repetir: toda a fila",
                RepeatMode.One => "Repetir: esta faixa (1)",
                _ => "Repetir: desativado"
            };
        });
    }

    private void UpdateRamLabel()
    {
        var wsMb = Environment.WorkingSet / (1024.0 * 1024.0);
        var managedMb = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);
        MemoryUsageLabel = $"{wsMb:F0} MB";
        MemoryTooltip = $"RAM processo (Working Set): {wsMb:F0} MB · Heap .NET: {managedMb:F0} MB";
    }

    private static string FormatTime(TimeSpan ts) =>
        ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");

    public void Dispose()
    {
        _ramTimer.Stop();
        _engine.TrackChanged -= OnEngineTrackChanged;
        _engine.PlaybackStateChanged -= OnEnginePlaybackStateChanged;
        _engine.PositionChanged -= OnEnginePositionChanged;
        _engine.StatusChanged -= OnEngineStatusChanged;
        _engine.SourceChanged -= OnEngineSourceChanged;
        _queue.QueueChanged -= OnQueueChanged;
    }
}

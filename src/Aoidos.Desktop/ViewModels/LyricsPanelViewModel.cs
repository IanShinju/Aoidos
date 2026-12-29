using System.Collections.ObjectModel;
using Aoidos.Audio.Queue;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class LyricsPanelViewModel : ViewModelBase, IDisposable
{
    private readonly IAudioEngine _engine;
    private readonly PlaybackQueueManager _queue;
    private readonly ILyricsProvider _lyricsProvider;
    private readonly UserPreferences _preferences;
    private CancellationTokenSource? _loadCts;

    public LyricsPanelViewModel(
        IAudioEngine engine,
        PlaybackQueueManager queue,
        ILyricsProvider lyricsProvider,
        UserPreferences preferences)
    {
        _engine = engine;
        _queue = queue;
        _lyricsProvider = lyricsProvider;
        _preferences = preferences;
        _preferStaticAlbumArt = preferences.PreferStaticAlbumArt;

        _engine.TrackChanged += OnTrackChanged;
        _engine.PositionChanged += OnPositionChanged;
        _queue.QueueChanged += RefreshUpNext;
    }

    public ObservableCollection<LyricLineViewModel> Lines { get; } = [];
    public ObservableCollection<QueueTrackViewModel> UpNext { get; } = [];

    [ObservableProperty]
    private bool _isOpen = true;

    [ObservableProperty]
    private double _panelWidth = 348;

    [ObservableProperty]
    private bool _isLyricsTab = true;

    [ObservableProperty]
    private bool _isQueueTab;

    [ObservableProperty]
    private bool _hasTrack;

    [ObservableProperty]
    private string _trackTitle = string.Empty;

    [ObservableProperty]
    private string _trackArtist = string.Empty;

    [ObservableProperty]
    private string _trackAlbum = string.Empty;

    [ObservableProperty]
    private string? _coverImageUrl;

    [ObservableProperty]
    private string _coverStartHex = "#2B323D";

    [ObservableProperty]
    private string _coverEndHex = "#101318";

    [ObservableProperty]
    private string _coverMonogram = "VÉ";

    [ObservableProperty]
    private bool _preferStaticAlbumArt = true;

    [ObservableProperty]
    private string _coverModeLabel = "Somente capa";

    [ObservableProperty]
    private string _coverModeTooltip = "Modo leve ativo: oculta vídeos e animações do YouTube, exibindo apenas a capa do álbum/single.";

    [ObservableProperty]
    private string _lyricsSourceBadge = "LRCLIB · Sincronizado";

    [ObservableProperty]
    private int _activeLineIndex = -1;

    [ObservableProperty]
    private string? _activeLyricText;

    [ObservableProperty]
    private bool _isAutoScrollPaused;

    [ObservableProperty]
    private string _emptyLyricsText = string.Empty;

    private bool _isSyncedLyrics = true;
    private string? _lyricsTrackId;
    private TimeSpan _lyricsDuration;

    [ObservableProperty]
    private bool _hasLyrics;

    [ObservableProperty]
    private bool _hasUpNext;

    public event Action<int>? ActiveLineIndexChanged;
    public event Action? PanelStateChanged;

    partial void OnIsOpenChanged(bool value)
    {
        PanelWidth = value ? 348 : 0;
        PanelStateChanged?.Invoke();
    }

    partial void OnPreferStaticAlbumArtChanged(bool value)
    {
        _preferences.PreferStaticAlbumArt = value;
        CoverModeLabel = value ? "Somente capa" : "Capa / Vídeo";
        CoverModeTooltip = value
            ? "Modo leve ativo: oculta vídeos e animações do YouTube, exibindo apenas a capa do álbum/single."
            : "Permitir vídeo/animação do YouTube quando disponível (clique para fixar somente capa estática).";
    }

    [RelayCommand]
    private void ToggleStaticAlbumArt()
    {
        PreferStaticAlbumArt = !PreferStaticAlbumArt;
    }

    [RelayCommand]
    private void SelectLyricsTab()
    {
        IsLyricsTab = true;
        IsQueueTab = false;
        IsOpen = true;
        // Release queue item VMs & thumbnails while user is reading lyrics
        UpNext.Clear();
        PanelStateChanged?.Invoke();
    }

    [RelayCommand]
    private void SelectQueueTab()
    {
        IsLyricsTab = false;
        IsQueueTab = true;
        IsOpen = true;
        RefreshUpNext();
        PanelStateChanged?.Invoke();
    }

    [RelayCommand]
    private void ResumeAutoScroll()
    {
        IsAutoScrollPaused = false;
        if (ActiveLineIndex >= 0)
            ActiveLineIndexChanged?.Invoke(ActiveLineIndex);
    }

    public void ToggleLyricsPane()
    {
        if (IsOpen && IsLyricsTab)
        {
            IsOpen = false;
        }
        else
        {
            IsLyricsTab = true;
            IsQueueTab = false;
            IsOpen = true;
            PanelStateChanged?.Invoke();
        }
    }

    public void ToggleQueuePane()
    {
        if (IsOpen && IsQueueTab)
        {
            IsOpen = false;
        }
        else
        {
            IsLyricsTab = false;
            IsQueueTab = true;
            IsOpen = true;
            RefreshUpNext();
            PanelStateChanged?.Invoke();
        }
    }

    public void NotifyManualScroll()
    {
        if (!IsAutoScrollPaused && Lines.Count > 0)
            IsAutoScrollPaused = true;
    }

    private void OnTrackChanged(Track? track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            HasTrack = track is not null;
            if (track is null)
            {
                _loadCts?.Cancel();
                _lyricsTrackId = null;
                ClearLines();
                return;
            }

            TrackTitle = track.Title;
            TrackArtist = track.Artist;
            TrackAlbum = track.Album;
            CoverImageUrl = track.ArtworkUrl;
            CoverStartHex = track.CoverStartHex;
            CoverEndHex = track.CoverEndHex;
            CoverMonogram = track.Monogram;
            IsAutoScrollPaused = false;

            _ = LoadLyricsForTrackAsync(track);
            RefreshUpNext();
        });
    }

    private void ClearLines()
    {
        Lines.Clear();
        ActiveLineIndex = -1;
        ActiveLyricText = null;
        HasLyrics = false;
        _isSyncedLyrics = false;
    }

    private async Task LoadLyricsForTrackAsync(Track track)
    {
        // Called when the song is picked and again when it starts, which is when its real length is known
        var duration = _engine.Duration;
        var isSameTrack = track.Id == _lyricsTrackId;
        if (isSameTrack && Math.Abs((duration - _lyricsDuration).TotalSeconds) <= 2)
            return;

        _lyricsTrackId = track.Id;
        _lyricsDuration = duration;
        if (!isSameTrack)
        {
            // The last song's lyrics must not stay while these are on their way
            ClearLines();
            LyricsSourceBadge = "Procurando letra";
            EmptyLyricsText = "Procurando letra...";
        }

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        try
        {
            var result = await _lyricsProvider.GetLyricsAsync(track, duration, ct);
            if (ct.IsCancellationRequested)
                return;

            ClearLines();
            if (result is null || result.Lines.Count == 0)
            {
                LyricsSourceBadge = result?.Source ?? "Letra indisponível";
                EmptyLyricsText = result is null
                    ? "Letra indisponível para esta faixa."
                    : "Consta como instrumental, sem letra.";
                return;
            }

            _isSyncedLyrics = result.IsSynced;
            LyricsSourceBadge = result.Source;
            foreach (var line in result.Lines)
            {
                Lines.Add(new LyricLineViewModel(line, SeekToLineAsync));
            }
            HasLyrics = Lines.Count > 0;

            if (_isSyncedLyrics)
                UpdateActiveLine(_engine.Position);
        }
        catch (OperationCanceledException)
        {
            // Expected on fast track switch
        }
        catch (HttpRequestException) when (!ct.IsCancellationRequested)
        {
            _lyricsTrackId = null; // playing it again asks again
            if (HasLyrics)
                return;

            LyricsSourceBadge = "Letra indisponível";
            EmptyLyricsText = "O serviço de letras não respondeu. Toque a música de novo para tentar outra vez.";
        }
    }

    private async Task SeekToLineAsync(TimeSpan timestamp)
    {
        if (!_isSyncedLyrics)
            return;

        IsAutoScrollPaused = false;
        await _engine.SeekAsync(timestamp);
        if (!_engine.IsPlaying)
            await _engine.PlayAsync();
    }

    private bool _isUiVisible = true;

    public void SetUiVisible(bool visible) => _isUiVisible = visible;

    private void OnPositionChanged(TimeSpan position)
    {
        if (!_isSyncedLyrics || !_isUiVisible)
            return;

        Dispatcher.UIThread.Post(() => UpdateActiveLine(position));
    }

    private void UpdateActiveLine(TimeSpan position)
    {
        if (Lines.Count == 0)
            return;

        int low = 0;
        int high = Lines.Count - 1;
        int found = 0;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            if (Lines[mid].Timestamp <= position)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (found == ActiveLineIndex)
            return;

        ActiveLineIndex = found;
        ActiveLyricText = Lines[found].Text;
        for (int i = 0; i < Lines.Count; i++)
        {
            Lines[i].IsActive = i == found;
            Lines[i].IsPast = i < found;
        }

        if (!IsAutoScrollPaused)
            ActiveLineIndexChanged?.Invoke(found);
    }

    private void RefreshUpNext()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsQueueTab)
            {
                if (UpNext.Count > 0)
                    UpNext.Clear();
                return;
            }

            UpNext.Clear();
            foreach (var (index, track) in _queue.GetUpNext().Take(45))
            {
                UpNext.Add(new QueueTrackViewModel(index, track, idx => _queue.JumpToIndexAsync(idx)));
            }
            HasUpNext = UpNext.Count > 0;
        });
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _engine.TrackChanged -= OnTrackChanged;
        _engine.PositionChanged -= OnPositionChanged;
        _queue.QueueChanged -= RefreshUpNext;
    }
}

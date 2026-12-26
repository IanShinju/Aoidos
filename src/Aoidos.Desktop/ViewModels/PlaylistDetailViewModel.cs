using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class PlaylistDetailViewModel : ViewModelBase
{
    private readonly Func<Track, IReadOnlyList<Track>, Task> _playTrack;
    private readonly Func<Playlist, bool, Task> _playPlaylist;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;
    private readonly Func<Playlist, bool> _isSaved;
    private readonly Func<Playlist, bool> _toggleSaved;

    public PlaylistDetailViewModel(
        Func<Track, IReadOnlyList<Track>, Task> playTrack,
        Func<Playlist, bool, Task> playPlaylist,
        Func<Track, Task> toggleLike,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState,
        Func<Playlist, bool> isSaved,
        Func<Playlist, bool> toggleSaved)
    {
        _playTrack = playTrack;
        _playPlaylist = playPlaylist;
        _toggleLike = toggleLike;
        _getPlaybackState = getPlaybackState;
        _isSaved = isSaved;
        _toggleSaved = toggleSaved;
    }

    [ObservableProperty]
    private IReadOnlyList<TrackRowViewModel> _tracks = [];

    /// <summary>The header is already on screen and the songs are still on their way.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoading;

    public bool IsEmpty => !IsLoading && Tracks.Count == 0;

    [ObservableProperty]
    private string _emptyMessage = "Nenhuma faixa por aqui ainda.";

    [ObservableProperty]
    private Playlist? _playlist;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _category = "PLAYLIST";

    [ObservableProperty]
    private string _metaLabel = string.Empty;

    [ObservableProperty]
    private string? _artworkUrl;

    [ObservableProperty]
    private string _coverStartHex = "#2B323D";

    [ObservableProperty]
    private string _coverEndHex = "#141019";

    [ObservableProperty]
    private string _monogram = "AO";

    [ObservableProperty]
    private bool _isLikedCollection;

    [ObservableProperty]
    private bool _canSave;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    [NotifyPropertyChangedFor(nameof(SaveTooltip))]
    private bool _isInLibrary;

    public string SaveLabel => IsInLibrary ? "Salva" : "Salvar";
    public string SaveTooltip => IsInLibrary ? "Tirar das suas playlists" : "Guardar uma cópia nas suas playlists";

    public void Load(Playlist playlist)
    {
        Playlist = playlist;
        Title = playlist.Title;
        Description = playlist.Description == playlist.Subtitle ? string.Empty : playlist.Description;
        Category = playlist.Category.ToUpperInvariant();
        MetaLabel = GetMetaLabel(playlist);
        ArtworkUrl = playlist.ArtworkUrl;
        CoverStartHex = playlist.CoverStartHex;
        CoverEndHex = playlist.CoverEndHex;
        Monogram = playlist.Monogram;
        IsLikedCollection = playlist.IsLikedCollection;
        CanSave = MusicProviderRouter.CanSavePlaylist(playlist);
        IsInLibrary = CanSave && _isSaved(playlist);

        var (currentId, isPlaying) = _getPlaybackState();
        Tracks = playlist.Tracks
            .Select((track, i) => new TrackRowViewModel(
                track, i + 1, t => _playTrack(t, playlist.Tracks), _toggleLike, currentId, isPlaying))
            .ToList();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static string GetMetaLabel(Playlist playlist)
    {
        if (playlist.TrackCount == 0)
            return playlist.Subtitle;

        // Some services leave the length out, and a partial sum would be wrong
        var hasAllDurations = playlist.Tracks.All(t => t.Duration > TimeSpan.Zero);
        return hasAllDurations
            ? $"{playlist.TrackCount} faixas · {playlist.TotalDurationLabel}"
            : $"{playlist.TrackCount} faixas";
    }

    public void SyncPlaybackState(string? currentTrackId, bool isPlaying)
    {
        foreach (var t in Tracks) t.UpdatePlaybackState(currentTrackId, isPlaying);
    }

    public void SyncLikedState(string trackId, bool liked)
    {
        foreach (var t in Tracks.Where(x => x.Track.Id == trackId)) t.IsLiked = liked;
    }

    [RelayCommand]
    private void ToggleSaved()
    {
        if (Playlist is not null && CanSave)
            IsInLibrary = _toggleSaved(Playlist);
    }

    [RelayCommand]
    private async Task PlayAllAsync()
    {
        if (Playlist is not null)
            await _playPlaylist(Playlist, false);
    }

    [RelayCommand]
    private async Task ShuffleAllAsync()
    {
        if (Playlist is not null)
            await _playPlaylist(Playlist, true);
    }
}

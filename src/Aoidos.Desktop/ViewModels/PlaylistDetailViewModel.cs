using System.Collections.ObjectModel;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class PlaylistDetailViewModel : ViewModelBase
{
    private readonly Func<Track, IReadOnlyList<Track>, Task> _playTrack;
    private readonly Func<Playlist, bool, Task> _playPlaylist;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;

    public PlaylistDetailViewModel(
        Func<Track, IReadOnlyList<Track>, Task> playTrack,
        Func<Playlist, bool, Task> playPlaylist,
        Func<Track, Task> toggleLike,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState)
    {
        _playTrack = playTrack;
        _playPlaylist = playPlaylist;
        _toggleLike = toggleLike;
        _getPlaybackState = getPlaybackState;
    }

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];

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

    public void Load(Playlist playlist)
    {
        Playlist = playlist;
        Title = playlist.Title;
        Description = playlist.Description;
        Category = playlist.Category.ToUpperInvariant();
        MetaLabel = playlist.TrackCount > 0 ? $"{playlist.TrackCount} faixas · {playlist.TotalDurationLabel}" : playlist.Subtitle;
        ArtworkUrl = playlist.ArtworkUrl;
        CoverStartHex = playlist.CoverStartHex;
        CoverEndHex = playlist.CoverEndHex;
        Monogram = playlist.Monogram;
        IsLikedCollection = playlist.IsLikedCollection;

        var (currentId, isPlaying) = _getPlaybackState();
        Tracks.Clear();
        for (int i = 0; i < playlist.Tracks.Count; i++)
        {
            Tracks.Add(new TrackRowViewModel(
                playlist.Tracks[i],
                i + 1,
                t => _playTrack(t, playlist.Tracks),
                _toggleLike,
                currentId,
                isPlaying));
        }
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

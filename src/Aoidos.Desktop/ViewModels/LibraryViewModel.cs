using System.Collections.ObjectModel;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class LibraryViewModel : ViewModelBase
{
    private readonly IYtMusicClient _client;
    private readonly Func<Track, IReadOnlyList<Track>, Task> _playTrack;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<Playlist, Task> _openPlaylist;
    private readonly Func<Playlist, Task> _playPlaylist;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;

    public LibraryViewModel(
        IYtMusicClient client,
        Func<Track, IReadOnlyList<Track>, Task> playTrack,
        Func<Track, Task> toggleLike,
        Func<Playlist, Task> openPlaylist,
        Func<Playlist, Task> playPlaylist,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState)
    {
        _client = client;
        _playTrack = playTrack;
        _toggleLike = toggleLike;
        _openPlaylist = openPlaylist;
        _playPlaylist = playPlaylist;
        _getPlaybackState = getPlaybackState;
    }

    public ObservableCollection<PlaylistCardViewModel> Playlists { get; } = [];
    public ObservableCollection<TrackRowViewModel> LikedTracks { get; } = [];
    public ObservableCollection<TrackRowViewModel> HistoryTracks { get; } = [];

    [ObservableProperty]
    private bool _isPlaylistsTab = true;

    [ObservableProperty]
    private bool _isLikedTab;

    [ObservableProperty]
    private bool _isHistoryTab;

    [RelayCommand]
    private void SelectPlaylistsTab()
    {
        IsPlaylistsTab = true;
        IsLikedTab = false;
        IsHistoryTab = false;
    }

    [RelayCommand]
    private void SelectLikedTab()
    {
        IsPlaylistsTab = false;
        IsLikedTab = true;
        IsHistoryTab = false;
    }

    [RelayCommand]
    private void SelectHistoryTab()
    {
        IsPlaylistsTab = false;
        IsLikedTab = false;
        IsHistoryTab = true;
    }

    public async Task LoadAsync()
    {
        var playlists = await _client.GetUserPlaylistsAsync();
        var liked = await _client.GetLikedTracksAsync();
        var history = await _client.GetHistoryTracksAsync();
        var (currentId, isPlaying) = _getPlaybackState();

        Playlists.Clear();
        foreach (var pl in playlists)
            Playlists.Add(new PlaylistCardViewModel(pl, _openPlaylist, _playPlaylist));

        LikedTracks.Clear();
        for (int i = 0; i < liked.Count; i++)
        {
            LikedTracks.Add(new TrackRowViewModel(
                liked[i], i + 1, t => _playTrack(t, liked), _toggleLike, currentId, isPlaying));
        }

        HistoryTracks.Clear();
        for (int i = 0; i < history.Count; i++)
        {
            HistoryTracks.Add(new TrackRowViewModel(
                history[i], i + 1, t => _playTrack(t, history), _toggleLike, currentId, isPlaying));
        }
    }

    public void SyncPlaybackState(string? currentTrackId, bool isPlaying)
    {
        foreach (var t in LikedTracks) t.UpdatePlaybackState(currentTrackId, isPlaying);
        foreach (var t in HistoryTracks) t.UpdatePlaybackState(currentTrackId, isPlaying);
    }

    public async Task SyncLikedStateAsync(string trackId, bool liked)
    {
        foreach (var t in HistoryTracks.Where(x => x.Track.Id == trackId)) t.IsLiked = liked;
        await LoadAsync();
    }
}

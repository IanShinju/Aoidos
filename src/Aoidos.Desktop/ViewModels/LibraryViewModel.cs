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

    private bool _playlistsLoaded;
    private bool _likedLoaded;
    private bool _historyLoaded;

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
        if (!_playlistsLoaded)
            _ = LoadPlaylistsTabAsync();
    }

    [RelayCommand]
    private void SelectLikedTab()
    {
        IsPlaylistsTab = false;
        IsLikedTab = true;
        IsHistoryTab = false;
        if (!_likedLoaded)
            _ = LoadLikedTabAsync();
    }

    [RelayCommand]
    private void SelectHistoryTab()
    {
        IsPlaylistsTab = false;
        IsLikedTab = false;
        IsHistoryTab = true;
        if (!_historyLoaded)
            _ = LoadHistoryTabAsync();
    }

    public void ResetCache()
    {
        _playlistsLoaded = false;
        _likedLoaded = false;
        _historyLoaded = false;
        Playlists.Clear();
        LikedTracks.Clear();
        HistoryTracks.Clear();
    }

    public Task LoadAsync()
    {
        ResetCache();
        if (IsLikedTab) return LoadLikedTabAsync();
        if (IsHistoryTab) return LoadHistoryTabAsync();
        return LoadPlaylistsTabAsync();
    }

    private async Task LoadPlaylistsTabAsync()
    {
        _playlistsLoaded = true;
        var playlists = await _client.GetUserPlaylistsAsync();
        Playlists.Clear();
        foreach (var pl in playlists)
            Playlists.Add(new PlaylistCardViewModel(pl, _openPlaylist, _playPlaylist));
    }

    private async Task LoadLikedTabAsync()
    {
        _likedLoaded = true;
        var liked = await _client.GetLikedTracksAsync();
        var (currentId, isPlaying) = _getPlaybackState();

        LikedTracks.Clear();
        for (int i = 0; i < liked.Count; i++)
        {
            LikedTracks.Add(new TrackRowViewModel(
                liked[i], i + 1, t => _playTrack(t, liked), _toggleLike, currentId, isPlaying));
        }
    }

    private async Task LoadHistoryTabAsync()
    {
        _historyLoaded = true;
        var history = await _client.GetHistoryTracksAsync();
        var (currentId, isPlaying) = _getPlaybackState();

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
        if (_likedLoaded)
            await LoadLikedTabAsync();
    }
}

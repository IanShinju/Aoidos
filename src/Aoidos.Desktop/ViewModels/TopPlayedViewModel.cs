using System.Collections.ObjectModel;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class TopPlayedViewModel : ViewModelBase
{
    private readonly IYtMusicClient _client;
    private readonly Func<Track, IReadOnlyList<Track>, Task> _playTrack;
    private readonly Func<IReadOnlyList<Track>, bool, Task> _playTrackList;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;
    private IReadOnlyList<Track> _rawTracks = Array.Empty<Track>();

    public TopPlayedViewModel(
        IYtMusicClient client,
        Func<Track, IReadOnlyList<Track>, Task> playTrack,
        Func<IReadOnlyList<Track>, bool, Task> playTrackList,
        Func<Track, Task> toggleLike,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState)
    {
        _client = client;
        _playTrack = playTrack;
        _playTrackList = playTrackList;
        _toggleLike = toggleLike;
        _getPlaybackState = getPlaybackState;
    }

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];

    public async Task LoadAsync()
    {
        var latest = await _client.GetMostPlayedAsync();
        var isSameRanking = latest.Select(t => (t.Id, t.PlayCount)).SequenceEqual(_rawTracks.Select(t => (t.Id, t.PlayCount)));
        if (isSameRanking)
            return;

        _rawTracks = latest;
        var (currentId, isPlaying) = _getPlaybackState();

        Tracks.Clear();
        for (int i = 0; i < _rawTracks.Count; i++)
        {
            Tracks.Add(new TrackRowViewModel(
                _rawTracks[i],
                i + 1,
                t => _playTrack(t, _rawTracks),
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
    private Task PlayAllAsync() => _playTrackList(_rawTracks, false);

    [RelayCommand]
    private Task ShuffleAllAsync() => _playTrackList(_rawTracks, true);
}

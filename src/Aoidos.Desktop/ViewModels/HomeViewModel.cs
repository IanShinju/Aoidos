using System.Collections.ObjectModel;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class HomeViewModel : ViewModelBase
{
    private readonly IYtMusicClient _client;
    private readonly Func<Track, IReadOnlyList<Track>?, bool, Task> _playTrack;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<Playlist, Task> _openPlaylist;
    private readonly Func<Playlist, Task> _playPlaylist;
    private readonly Action _openTopPlayed;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;

    public HomeViewModel(
        IYtMusicClient client,
        Func<Track, IReadOnlyList<Track>?, bool, Task> playTrack,
        Func<Track, Task> toggleLike,
        Func<Playlist, Task> openPlaylist,
        Func<Playlist, Task> playPlaylist,
        Action openTopPlayed,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState)
    {
        _client = client;
        _playTrack = playTrack;
        _toggleLike = toggleLike;
        _openPlaylist = openPlaylist;
        _playPlaylist = playPlaylist;
        _openTopPlayed = openTopPlayed;
        _getPlaybackState = getPlaybackState;

        GreetingText = GetGreeting();
    }

    public string GreetingText { get; }
    public ObservableCollection<TrackRowViewModel> QuickPicks { get; } = [];
    public ObservableCollection<PlaylistCardViewModel> RecommendedPlaylists { get; } = [];
    public ObservableCollection<TrackRowViewModel> MostPlayed { get; } = [];
    public ObservableCollection<PlaylistCardViewModel> PersonalMixes { get; } = [];

    [ObservableProperty]
    private string _quickPicksSubtitle = "Suas escolhas rápidas para dar o play";

    public async Task LoadAsync()
    {
        var sections = await _client.GetHomeFeedAsync();
        var (currentId, isPlaying) = _getPlaybackState();

        QuickPicks.Clear();
        RecommendedPlaylists.Clear();
        MostPlayed.Clear();
        PersonalMixes.Clear();

        foreach (var section in sections)
        {
            switch (section.Layout)
            {
                case HomeSectionLayout.QuickPicksGrid:
                    QuickPicksSubtitle = section.Subtitle ?? "Suas escolhas rápidas";
                    for (int i = 0; i < section.Tracks.Count; i++)
                    {
                        // Clicking any song in "Ouvir novamente" starts a live personalized Radio queue (just like YTM!)
                        QuickPicks.Add(new TrackRowViewModel(
                            section.Tracks[i],
                            i + 1,
                            t => _playTrack(t, null, true),
                            _toggleLike,
                            currentId,
                            isPlaying));
                    }
                    break;

                case HomeSectionLayout.PlaylistCarousel:
                    foreach (var pl in section.Playlists)
                        RecommendedPlaylists.Add(new PlaylistCardViewModel(pl, _openPlaylist, _playPlaylist));
                    break;

                case HomeSectionLayout.RankedTrackList:
                    for (int i = 0; i < section.Tracks.Count; i++)
                    {
                        var context = section.Tracks;
                        MostPlayed.Add(new TrackRowViewModel(
                            section.Tracks[i],
                            i + 1,
                            t => _playTrack(t, context, false),
                            _toggleLike,
                            currentId,
                            isPlaying));
                    }
                    break;

                case HomeSectionLayout.PersonalMixes:
                    foreach (var mix in section.Playlists)
                        PersonalMixes.Add(new PlaylistCardViewModel(mix, _openPlaylist, _playPlaylist));
                    break;
            }
        }
    }

    public void SyncPlaybackState(string? currentTrackId, bool isPlaying)
    {
        foreach (var t in QuickPicks) t.UpdatePlaybackState(currentTrackId, isPlaying);
        foreach (var t in MostPlayed) t.UpdatePlaybackState(currentTrackId, isPlaying);
    }

    public void SyncLikedState(string trackId, bool liked)
    {
        foreach (var t in QuickPicks.Where(x => x.Track.Id == trackId)) t.IsLiked = liked;
        foreach (var t in MostPlayed.Where(x => x.Track.Id == trackId)) t.IsLiked = liked;
    }

    [RelayCommand]
    private void OpenTopPlayed() => _openTopPlayed();

    private static string GetGreeting()
    {
        var hour = DateTime.Now.Hour;
        return hour switch
        {
            >= 5 and < 12 => "Bom dia",
            >= 12 and < 18 => "Boa tarde",
            _ => "Boa noite"
        };
    }
}

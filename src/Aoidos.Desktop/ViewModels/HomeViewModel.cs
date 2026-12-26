using System.Collections.ObjectModel;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class HomeViewModel : ViewModelBase
{
    private readonly MusicProviderRouter _router;
    private readonly Func<Track, IReadOnlyList<Track>?, bool, Task> _playTrack;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<Playlist, Task> _openPlaylist;
    private readonly Func<Playlist, Task> _playPlaylist;
    private readonly Action _openTopPlayed;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;

    public HomeViewModel(
        MusicProviderRouter router,
        Func<Track, IReadOnlyList<Track>?, bool, Task> playTrack,
        Func<Track, Task> toggleLike,
        Func<Playlist, Task> openPlaylist,
        Func<Playlist, Task> playPlaylist,
        Action openTopPlayed,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState)
    {
        _router = router;
        _playTrack = playTrack;
        _toggleLike = toggleLike;
        _openPlaylist = openPlaylist;
        _playPlaylist = playPlaylist;
        _openTopPlayed = openTopPlayed;
        _getPlaybackState = getPlaybackState;

        GreetingText = GetGreeting();
    }

    public string GreetingText { get; }
    public ObservableCollection<HomeSectionViewModel> Sections { get; } = [];

    [ObservableProperty]
    private bool _isLoadingMore;

    [ObservableProperty]
    private bool _isEmpty;

    // The view is rebuilt on every navigation, so going back returns to the same spot
    [ObservableProperty]
    private Vector _scrollOffset;

    /// <summary>First songs on the page, used to warm up the audio cache.</summary>
    public IEnumerable<Track> SeedTracks => Sections.SelectMany(s => s.TrackRows).Select(r => r.Track);

    /// <summary>Shows the saved feed right away. Returns false when nothing has been saved yet.</summary>
    public bool ShowCached()
    {
        var sections = _router.GetCachedHomeFeed();
        if (sections.Count == 0)
            return false;

        Apply(sections);
        return true;
    }

    public async Task LoadAsync()
    {
        Apply(await _router.GetHomeFeedAsync());
        IsEmpty = Sections.Count == 0;
    }

    /// <summary>Called as the user nears the end of the page; each call costs a single small request.</summary>
    public async Task LoadMoreAsync()
    {
        if (IsLoadingMore || !_router.HasMoreHomeSections)
            return;

        IsLoadingMore = true;
        try
        {
            Apply(await _router.GetMoreHomeSectionsAsync());
        }
        catch
        {
            // Offline: keep what is on screen, scrolling again retries the next page
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    /// <summary>Updates the page in place: unchanged rows keep their covers and scroll position.</summary>
    private void Apply(IReadOnlyList<HomeSection> sections)
    {
        var existing = Sections.ToDictionary(s => s.Signature);
        var next = new List<HomeSectionViewModel>(sections.Count);
        var used = new HashSet<string>();
        foreach (var section in sections.Where(s => s.HasContent))
        {
            var signature = HomeSectionViewModel.SignatureOf(section);
            if (used.Add(signature))
                next.Add(existing.TryGetValue(signature, out var same) ? same : CreateSection(section, signature));
        }

        Sections.SyncTo(next);
    }

    private HomeSectionViewModel CreateSection(HomeSection section, string signature)
    {
        var (currentId, isPlaying) = _getPlaybackState();

        List<TrackRowViewModel> Rows(Func<Track, Task> play) => section.Tracks
            .Select((t, i) => new TrackRowViewModel(t, i + 1, play, _toggleLike, currentId, isPlaying))
            .ToList();

        switch (section.Layout)
        {
            case HomeSectionLayout.QuickPicksGrid:
                // Clicking any song in "Ouvir novamente" starts a live personalized Radio queue (just like YTM!)
                return new HomeTrackGridViewModel(section, signature, Rows(PlayRadioAsync));

            case HomeSectionLayout.RankedTrackList:
                return new HomeRankedListViewModel(
                    section, signature, Rows(t => _playTrack(t, section.Tracks, false)), OpenTopPlayedCommand);

            default:
                var cards = section.Cards.Count > 0
                    ? section.Cards
                    : section.Playlists.Select(p => new HomeCard(p, null));
                return new HomeCarouselViewModel(section, signature, cards
                    .Select(c => c.Playlist is not null
                        ? new HomeCardViewModel(c.Playlist, _openPlaylist, _playPlaylist)
                        : new HomeCardViewModel(c.Track!, PlayRadioAsync))
                    .ToList());
        }
    }

    private Task PlayRadioAsync(Track track) => _playTrack(track, null, true);

    public void SyncPlaybackState(string? currentTrackId, bool isPlaying)
    {
        foreach (var row in Sections.SelectMany(s => s.TrackRows))
            row.UpdatePlaybackState(currentTrackId, isPlaying);
    }

    public void SyncLikedState(string trackId, bool liked)
    {
        foreach (var row in Sections.SelectMany(s => s.TrackRows).Where(r => r.Track.Id == trackId))
            row.IsLiked = liked;
    }

    [RelayCommand]
    private void OpenTopPlayed() => _openTopPlayed();

    private static string GetGreeting() => "Bem-vindo ao Aoidos";
}

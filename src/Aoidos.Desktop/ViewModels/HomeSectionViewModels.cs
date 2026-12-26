using Aoidos.Core.Models;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

/// <summary>One row of the Home page. The concrete type picks the layout in HomeView.axaml.</summary>
public abstract class HomeSectionViewModel : ViewModelBase
{
    protected HomeSectionViewModel(HomeSection section, string signature)
    {
        Id = section.Id;
        Title = section.Title;
        Subtitle = section.Subtitle ?? string.Empty;
        SourceId = section.SourceId;
        Signature = signature;
    }

    public string Id { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string SourceId { get; }
    public bool IsSpotifySource => SourceId == "spotify";
    public bool IsYouTubeSource => SourceId == "youtube-music";

    /// <summary>Changes only when the visible content changes, so a refresh can keep identical rows untouched.</summary>
    public string Signature { get; }

    public virtual IReadOnlyList<TrackRowViewModel> TrackRows => [];

    /// <summary>Space reserved on the page until the row is drawn for the first time.</summary>
    public abstract double EstimatedHeight { get; }

    public static string SignatureOf(HomeSection section) => string.Join('|',
        section.Tracks.Select(t => t.Id)
            .Concat(section.Playlists.Select(p => p.Id))
            .Concat(section.Cards.Select(c => c.Id))
            .Prepend(section.Subtitle)
            .Prepend(section.Title)
            .Prepend(section.Id));
}

public sealed class HomeTrackGridViewModel(HomeSection section, string signature, IReadOnlyList<TrackRowViewModel> rows)
    : HomeSectionViewModel(section, signature)
{
    public override IReadOnlyList<TrackRowViewModel> TrackRows { get; } = rows;
    public override double EstimatedHeight => 84 + (TrackRows.Count + 1) / 2 * 60;
}

public sealed class HomeRankedListViewModel(
    HomeSection section, string signature, IReadOnlyList<TrackRowViewModel> rows, IRelayCommand openAllCommand)
    : HomeSectionViewModel(section, signature)
{
    public override IReadOnlyList<TrackRowViewModel> TrackRows { get; } = rows;
    public IRelayCommand OpenAllCommand { get; } = openAllCommand;
    public override double EstimatedHeight => 82 + TrackRows.Count * 50;
}

public sealed partial class HomeCarouselViewModel(HomeSection section, string signature, IReadOnlyList<HomeCardViewModel> cards)
    : HomeSectionViewModel(section, signature)
{
    public IReadOnlyList<HomeCardViewModel> Cards { get; } = cards;
    public override double EstimatedHeight => 315;

    // Rows are recycled while scrolling the page, so each one remembers its own horizontal position
    [ObservableProperty]
    private Vector _scrollOffset;
}

/// <summary>A playlist, album or song card. Clicking a song starts its radio, like the quick picks do.</summary>
public sealed partial class HomeCardViewModel : ViewModelBase
{
    private readonly Func<Task> _open;
    private readonly Func<Task> _play;

    public HomeCardViewModel(Playlist playlist, Func<Playlist, Task> open, Func<Playlist, Task> play)
    {
        _open = () => open(playlist);
        _play = () => play(playlist);
        Title = playlist.Title;
        Subtitle = playlist.Subtitle;
        ArtworkUrl = playlist.ArtworkUrl;
        StartHex = playlist.CoverStartHex;
        EndHex = playlist.CoverEndHex;
        Monogram = playlist.Monogram;
        IsLikedCollection = playlist.IsLikedCollection;
    }

    public HomeCardViewModel(Track track, Func<Track, Task> play)
    {
        _open = _play = () => play(track);
        Title = track.Title;
        Subtitle = track.Artist;
        ArtworkUrl = track.ArtworkUrl;
        StartHex = track.CoverStartHex;
        EndHex = track.CoverEndHex;
        Monogram = track.Monogram;
    }

    public string Title { get; }
    public string Subtitle { get; }
    public string? ArtworkUrl { get; }
    public string StartHex { get; }
    public string EndHex { get; }
    public string Monogram { get; }
    public bool IsLikedCollection { get; }

    [RelayCommand]
    private Task OpenAsync() => _open();

    [RelayCommand]
    private Task PlayAsync() => _play();
}

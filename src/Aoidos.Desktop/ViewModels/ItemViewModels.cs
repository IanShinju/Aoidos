using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class TrackRowViewModel : ViewModelBase
{
    private readonly Func<Track, Task> _onPlay;
    private readonly Func<Track, Task> _onToggleLike;

    public TrackRowViewModel(
        Track track,
        int rank,
        Func<Track, Task> onPlay,
        Func<Track, Task> onToggleLike,
        string? currentTrackId = null,
        bool isPlaying = false)
    {
        Track = track;
        Rank = rank;
        _onPlay = onPlay;
        _onToggleLike = onToggleLike;
        _isLiked = track.IsLiked;
        _isCurrentTrack = currentTrackId == track.Id;
        _isPlayingThis = _isCurrentTrack && isPlaying;
    }

    public Track Track { get; }
    public int Rank { get; }
    public string RankLabel => Rank.ToString("D2");
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Album => Track.Album;
    public string ArtistAlbum => $"{Track.Artist} · {Track.Album}";
    public string DurationFormatted => Track.DurationFormatted;
    public string PlayCountLabel => Track.PlayCount > 0 ? $"{Track.PlayCount} plays" : string.Empty;
    public string? ArtworkUrl => Track.ArtworkUrl;
    public string StartHex => Track.CoverStartHex;
    public string EndHex => Track.CoverEndHex;
    public string Monogram => Track.Monogram;

    public string SourceId => Track.SourceId;
    public bool IsSpotifySource => SourceId.Equals("spotify", StringComparison.OrdinalIgnoreCase);
    public bool IsYouTubeSource => SourceId.Equals("youtube-music", StringComparison.OrdinalIgnoreCase);
    public bool IsLocalSource => SourceId.Equals("local", StringComparison.OrdinalIgnoreCase);
    public bool IsAudiusSource => SourceId.Equals("audius", StringComparison.OrdinalIgnoreCase);
    public string SourceTooltip => SourceId switch
    {
        "spotify" => "Origem: Spotify",
        "local" => "Arquivo local offline",
        "audius" => "Origem: Audius (Livre)",
        _ => "Recomendação: YouTube Music"
    };

    [ObservableProperty]
    private bool _isLiked;

    [ObservableProperty]
    private bool _isCurrentTrack;

    [ObservableProperty]
    private bool _isPlayingThis;

    public void UpdatePlaybackState(string? currentTrackId, bool isPlaying)
    {
        IsCurrentTrack = currentTrackId == Track.Id;
        IsPlayingThis = IsCurrentTrack && isPlaying;
    }

    [RelayCommand]
    private Task PlayAsync() => _onPlay(Track);

    [RelayCommand]
    private Task ToggleLikeAsync() => _onToggleLike(Track);
}

public sealed partial class PlaylistCardViewModel : ViewModelBase
{
    private readonly Func<Playlist, Task> _onOpen;
    private readonly Func<Playlist, Task> _onPlay;

    public PlaylistCardViewModel(
        Playlist playlist,
        Func<Playlist, Task> onOpen,
        Func<Playlist, Task> onPlay)
    {
        Playlist = playlist;
        _onOpen = onOpen;
        _onPlay = onPlay;
    }

    public Playlist Playlist { get; }
    public string Id => Playlist.Id;
    public string Title => Playlist.Title;
    public string Subtitle => Playlist.Subtitle;
    public string TrackCountLabel => Playlist.TrackCount > 0 ? $"{Playlist.TrackCount} faixas" : Playlist.Subtitle;
    public string? ArtworkUrl => Playlist.ArtworkUrl;
    public string StartHex => Playlist.CoverStartHex;
    public string EndHex => Playlist.CoverEndHex;
    public string Monogram => Playlist.Monogram;
    public bool IsLikedCollection => Playlist.IsLikedCollection;

    public string SourceId => Playlist.SourceId;
    public bool IsAoidosSource => SourceId.Equals("aoidos", StringComparison.OrdinalIgnoreCase);
    public bool IsSpotifySource => SourceId.Equals("spotify", StringComparison.OrdinalIgnoreCase);
    public bool IsYouTubeSource => SourceId.Equals("youtube-music", StringComparison.OrdinalIgnoreCase);
    public bool IsLocalSource => SourceId.Equals("local", StringComparison.OrdinalIgnoreCase);
    public string SourceTooltip => SourceId switch
    {
        "aoidos" => "Playlist do Aoidos",
        "spotify" => "Playlist do Spotify",
        "local" => "Pasta local offline",
        "custom" => "Playlist criada no Aoidos",
        _ => "Playlist do YouTube Music"
    };

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private Task OpenAsync() => _onOpen(Playlist);

    [RelayCommand]
    private Task PlayAsync() => _onPlay(Playlist);
}

public sealed partial class LyricLineViewModel : ViewModelBase
{
    private readonly Func<TimeSpan, Task> _onSeek;

    public LyricLineViewModel(LyricLine line, Func<TimeSpan, Task> onSeek)
    {
        Timestamp = line.Timestamp;
        Text = line.Text;
        IsInstrumental = line.IsInstrumental;
        _onSeek = onSeek;
    }

    public TimeSpan Timestamp { get; }
    public string Text { get; }
    public bool IsInstrumental { get; }

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isPast;

    [RelayCommand]
    private Task SeekAsync() => _onSeek(Timestamp);
}

public sealed partial class QueueTrackViewModel : ViewModelBase
{
    private readonly Func<int, Task> _onJump;

    public QueueTrackViewModel(int queueIndex, Track track, Func<int, Task> onJump)
    {
        QueueIndex = queueIndex;
        Track = track;
        _onJump = onJump;
    }

    public int QueueIndex { get; }
    public Track Track { get; }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string DurationFormatted => Track.DurationFormatted;
    public string? ArtworkUrl => Track.ArtworkUrl;
    public string StartHex => Track.CoverStartHex;
    public string EndHex => Track.CoverEndHex;
    public string Monogram => Track.Monogram;

    public string SourceId => Track.SourceId;
    public bool IsSpotifySource => SourceId.Equals("spotify", StringComparison.OrdinalIgnoreCase);
    public bool IsYouTubeSource => SourceId.Equals("youtube-music", StringComparison.OrdinalIgnoreCase);
    public bool IsLocalSource => SourceId.Equals("local", StringComparison.OrdinalIgnoreCase);
    public string SourceTooltip => SourceId switch
    {
        "spotify" => "Origem: Spotify",
        "local" => "Arquivo local offline",
        "audius" => "Origem: Audius",
        _ => "Recomendação: YouTube Music"
    };

    [RelayCommand]
    private Task JumpAsync() => _onJump(QueueIndex);
}

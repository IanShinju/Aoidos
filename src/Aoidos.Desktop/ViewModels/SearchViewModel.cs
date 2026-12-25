using System.Collections.ObjectModel;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class SearchViewModel : ViewModelBase
{
    private readonly IYtMusicClient _client;
    private readonly Func<Track, IReadOnlyList<Track>, Task> _playTrack;
    private readonly Func<Track, Task> _toggleLike;
    private readonly Func<Playlist, Task> _openPlaylist;
    private readonly Func<Playlist, Task> _playPlaylist;
    private readonly Action<string> _applySuggestion;
    private readonly Func<(string? TrackId, bool IsPlaying)> _getPlaybackState;
    private CancellationTokenSource? _searchCts;

    public SearchViewModel(
        IYtMusicClient client,
        Func<Track, IReadOnlyList<Track>, Task> playTrack,
        Func<Track, Task> toggleLike,
        Func<Playlist, Task> openPlaylist,
        Func<Playlist, Task> playPlaylist,
        Action<string> applySuggestion,
        Func<(string? TrackId, bool IsPlaying)> getPlaybackState)
    {
        _client = client;
        _playTrack = playTrack;
        _toggleLike = toggleLike;
        _openPlaylist = openPlaylist;
        _playPlaylist = playPlaylist;
        _applySuggestion = applySuggestion;
        _getPlaybackState = getPlaybackState;

        QuickSuggestions = ["Éolo", "Synthwave", "Foco", "Kaelen", "Acústico", "Noite"];
    }

    public IReadOnlyList<string> QuickSuggestions { get; }
    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];
    public ObservableCollection<PlaylistCardViewModel> Playlists { get; } = [];

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private bool _hasQuery;

    [ObservableProperty]
    private bool _hasResults;

    [ObservableProperty]
    private bool _showEmptyState;

    [ObservableProperty]
    private TrackRowViewModel? _topTrack;

    public async Task SearchAsync(string query)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        Query = query.Trim();
        HasQuery = !string.IsNullOrEmpty(Query);

        if (!HasQuery)
        {
            ClearResults();
            return;
        }

        try
        {
            // Debounce typing so 12 keystrokes fire 1 request instead of 12 parallel JSON parses
            await Task.Delay(280, ct);

            var result = await _client.SearchAsync(Query, ct);
            if (ct.IsCancellationRequested)
                return;

            var (currentId, isPlaying) = _getPlaybackState();

            Tracks.Clear();
            Playlists.Clear();
            TopTrack = null;

            if (result.TopTrack is not null)
            {
                TopTrack = new TrackRowViewModel(
                    result.TopTrack, 1, t => _playTrack(t, result.Tracks), _toggleLike, currentId, isPlaying);
            }

            for (int i = 0; i < result.Tracks.Count; i++)
            {
                Tracks.Add(new TrackRowViewModel(
                    result.Tracks[i], i + 1, t => _playTrack(t, result.Tracks), _toggleLike, currentId, isPlaying));
            }

            foreach (var pl in result.Playlists)
                Playlists.Add(new PlaylistCardViewModel(pl, _openPlaylist, _playPlaylist));

            HasResults = Tracks.Count > 0 || Playlists.Count > 0;
            ShowEmptyState = !HasResults;
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke
        }
    }

    public void ClearResults()
    {
        _searchCts?.Cancel();
        Tracks.Clear();
        Playlists.Clear();
        TopTrack = null;
        HasResults = false;
        ShowEmptyState = false;
    }

    public void SyncPlaybackState(string? currentTrackId, bool isPlaying)
    {
        TopTrack?.UpdatePlaybackState(currentTrackId, isPlaying);
        foreach (var t in Tracks) t.UpdatePlaybackState(currentTrackId, isPlaying);
    }

    public void SyncLikedState(string trackId, bool liked)
    {
        if (TopTrack?.Track.Id == trackId) TopTrack.IsLiked = liked;
        foreach (var t in Tracks.Where(x => x.Track.Id == trackId)) t.IsLiked = liked;
    }

    [RelayCommand]
    private void UseSuggestion(string suggestion) => _applySuggestion(suggestion);
}

using System.Collections.ObjectModel;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class SelectableTrackItem : ViewModelBase
{
    private readonly Action<SelectableTrackItem> _onToggle;

    public SelectableTrackItem(Track track, bool isSelected, Action<SelectableTrackItem> onToggle)
    {
        Track = track;
        _isSelected = isSelected;
        _onToggle = onToggle;
    }

    public Track Track { get; }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string DurationFormatted => Track.DurationFormatted;
    public string? ArtworkUrl => Track.ArtworkUrl;
    public string StartHex => Track.CoverStartHex;
    public string EndHex => Track.CoverEndHex;
    public string Monogram => Track.Monogram;

    public bool IsSpotifySource => Track.SourceId.Equals("spotify", StringComparison.OrdinalIgnoreCase);
    public bool IsYouTubeSource => Track.SourceId.Equals("youtube-music", StringComparison.OrdinalIgnoreCase);
    public bool IsLocalSource => Track.SourceId.Equals("local", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Toggle()
    {
        IsSelected = !IsSelected;
        _onToggle(this);
    }
}

public sealed partial class CreatePlaylistViewModel : ViewModelBase
{
    private readonly MusicProviderRouter _router;
    private readonly Dictionary<string, Track> _selectedTracks = new(StringComparer.OrdinalIgnoreCase);
    private List<Track> _mostPlayedCache = [];
    private CancellationTokenSource? _searchCts;

    public CreatePlaylistViewModel(MusicProviderRouter router)
    {
        _router = router;
    }

    public ObservableCollection<SelectableTrackItem> DisplayedTracks { get; } = [];

    public event Action<Playlist>? PlaylistCreated;

    [ObservableProperty]
    private string _playlistName = string.Empty;

    [ObservableProperty]
    private string _importLinkUrl = string.Empty;

    [ObservableProperty]
    private Bitmap? _coverPreview;

    [ObservableProperty]
    private bool _hasCoverPreview;

    [ObservableProperty]
    private string? _coverFilePath;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _listSectionTitle = "MAIS OUVIDAS · CLIQUE PARA ADICIONAR";

    [ObservableProperty]
    private string _selectedCountLabel = "Nenhuma faixa selecionada";

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private bool _isSaving;

    [ObservableProperty]
    private string? _statusMessage;

    public async Task InitializeAsync()
    {
        IsSearching = true;
        try
        {
            var top = await _router.GetMostPlayedAsync();
            _mostPlayedCache = top.ToList();
            PopulateDisplayedTracks(_mostPlayedCache, "MAIS OUVIDAS · CLIQUE PARA ADICIONAR");
        }
        finally
        {
            IsSearching = false;
        }
    }

    public void SetCoverImage(Bitmap preview, string savedPath)
    {
        CoverPreview = preview;
        CoverFilePath = savedPath;
        HasCoverPreview = true;
        StatusMessage = null;
    }

    public void ShowInvalidPhotoMessage()
    {
        StatusMessage = "Apenas fotos são aceitas (PNG, JPG, WebP ou BMP).";
    }

    [RelayCommand]
    private void ClearCover()
    {
        CoverPreview = null;
        CoverFilePath = null;
        HasCoverPreview = false;
    }

    [RelayCommand]
    private async Task SearchTracksAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        var q = SearchQuery.Trim();
        if (string.IsNullOrEmpty(q))
        {
            PopulateDisplayedTracks(_mostPlayedCache, "MAIS OUVIDAS · CLIQUE PARA ADICIONAR");
            return;
        }

        IsSearching = true;
        StatusMessage = null;
        try
        {
            var result = await _router.SearchAsync(q, ct);
            if (ct.IsCancellationRequested)
                return;

            PopulateDisplayedTracks(result.Tracks, $"RESULTADOS PARA \"{q.ToUpperInvariant()}\"");
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchQuery = string.Empty;
        PopulateDisplayedTracks(_mostPlayedCache, "MAIS OUVIDAS · CLIQUE PARA ADICIONAR");
    }

    [RelayCommand]
    private async Task CreatePlaylistAsync()
    {
        if (IsSaving)
            return;

        IsSaving = true;
        StatusMessage = string.IsNullOrWhiteSpace(ImportLinkUrl)
            ? "Criando playlist..."
            : "Importando faixas do link...";

        try
        {
            var picked = _selectedTracks.Values.ToList();
            var result = await _router.CreateOrImportPlaylistAsync(
                PlaylistName,
                ImportLinkUrl,
                CoverFilePath,
                picked);

            if (!result.Success || result.Playlist is null)
            {
                StatusMessage = result.Message ?? "Não foi possível criar a playlist.";
                return;
            }

            PlaylistCreated?.Invoke(result.Playlist);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void PopulateDisplayedTracks(IReadOnlyList<Track> tracks, string header)
    {
        ListSectionTitle = header;
        DisplayedTracks.Clear();
        foreach (var t in tracks.Take(35))
        {
            var isSel = _selectedTracks.ContainsKey(t.Id);
            DisplayedTracks.Add(new SelectableTrackItem(t, isSel, OnTrackToggled));
        }
    }

    private void OnTrackToggled(SelectableTrackItem item)
    {
        if (item.IsSelected)
            _selectedTracks[item.Track.Id] = item.Track;
        else
            _selectedTracks.Remove(item.Track.Id);

        SelectedCountLabel = _selectedTracks.Count switch
        {
            0 => "Nenhuma faixa selecionada",
            1 => "1 faixa selecionada",
            var n => $"{n} faixas selecionadas"
        };
    }
}

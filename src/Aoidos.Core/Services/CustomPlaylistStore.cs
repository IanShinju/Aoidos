using System.Text.Json;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Persists user-created and link-imported playlists (from Spotify or YouTube Music URLs)
/// locally in %LocalAppData%\Aoidos\custom-playlists.json.
/// </summary>
public sealed class CustomPlaylistStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly object _lock = new();
    private List<Playlist>? _cache;

    public CustomPlaylistStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "custom-playlists.json");
    }

    public IReadOnlyList<Playlist> LoadAll()
    {
        lock (_lock)
        {
            if (_cache is not null)
                return _cache.ToList();

            var result = new List<Playlist>();
            try
            {
                if (File.Exists(_filePath))
                {
                    var json = File.ReadAllText(_filePath);
                    var dtos = JsonSerializer.Deserialize<List<SavedPlaylistDto>>(json);
                    if (dtos is not null)
                    {
                        foreach (var dto in dtos)
                            result.Add(dto.ToDomain());
                    }
                }
            }
            catch
            {
                // Corrupt file fallback: start fresh
            }

            _cache = result;
            return _cache.ToList();
        }
    }

    public Playlist? GetById(string id)
    {
        var all = LoadAll();
        return all.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public void SavePlaylist(Playlist playlist)
    {
        lock (_lock)
        {
            var list = _cache ?? LoadAll().ToList();
            var idx = list.FindIndex(p => p.Id.Equals(playlist.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                list[idx] = playlist;
            else
                list.Insert(0, playlist);

            _cache = list;
            PersistLocked(list);
        }
    }

    public void DeletePlaylist(string playlistId)
    {
        lock (_lock)
        {
            var list = _cache ?? LoadAll().ToList();
            list.RemoveAll(p => p.Id.Equals(playlistId, StringComparison.OrdinalIgnoreCase));
            _cache = list;
            PersistLocked(list);
        }
    }

    private void PersistLocked(List<Playlist> list)
    {
        try
        {
            var dtos = list.Select(SavedPlaylistDto.FromDomain).ToList();
            File.WriteAllText(_filePath, JsonSerializer.Serialize(dtos, JsonOpts));
        }
        catch { }
    }

    private sealed class SavedPlaylistDto
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = "Playlist";
        public string SourceId { get; set; } = "custom";
        public string AccentHex { get; set; } = "#D4A574";
        public string CoverStartHex { get; set; } = "#2B323D";
        public string CoverEndHex { get; set; } = "#101318";
        public string Monogram { get; set; } = "AO";
        public string? ArtworkUrl { get; set; }
        public List<SavedTrackDto> Tracks { get; set; } = [];

        public static SavedPlaylistDto FromDomain(Playlist p) => new()
        {
            Id = p.Id,
            Title = p.Title,
            Subtitle = p.Subtitle,
            Description = p.Description,
            Category = p.Category,
            SourceId = p.SourceId,
            AccentHex = p.AccentHex,
            CoverStartHex = p.CoverStartHex,
            CoverEndHex = p.CoverEndHex,
            Monogram = p.Monogram,
            ArtworkUrl = p.ArtworkUrl,
            Tracks = p.Tracks.Select(SavedTrackDto.FromDomain).ToList()
        };

        public Playlist ToDomain() => new()
        {
            Id = Id,
            Title = Title,
            Subtitle = Subtitle,
            Description = Description,
            Category = Category,
            SourceId = SourceId,
            AccentHex = AccentHex,
            CoverStartHex = CoverStartHex,
            CoverEndHex = CoverEndHex,
            Monogram = Monogram,
            ArtworkUrl = ArtworkUrl,
            Tracks = Tracks.Select(t => t.ToDomain()).ToList()
        };
    }

    private sealed class SavedTrackDto
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public double DurationSeconds { get; set; } = 210;
        public string SourceId { get; set; } = "spotify";
        public string? ArtworkUrl { get; set; }
        public string? LocalFilePath { get; set; }
        public string? DirectStreamUrl { get; set; }
        public string AccentHex { get; set; } = "#7FA89B";
        public string CoverStartHex { get; set; } = "#22332F";
        public string CoverEndHex { get; set; } = "#0E1414";
        public string Monogram { get; set; } = "AO";
        public string QualityLabel { get; set; } = "Hub";

        public static SavedTrackDto FromDomain(Track t) => new()
        {
            Id = t.Id,
            Title = t.Title,
            Artist = t.Artist,
            Album = t.Album,
            DurationSeconds = t.Duration.TotalSeconds,
            SourceId = t.SourceId,
            ArtworkUrl = t.ArtworkUrl,
            LocalFilePath = t.LocalFilePath,
            DirectStreamUrl = t.DirectStreamUrl,
            AccentHex = t.AccentHex,
            CoverStartHex = t.CoverStartHex,
            CoverEndHex = t.CoverEndHex,
            Monogram = t.Monogram,
            QualityLabel = t.QualityLabel
        };

        public Track ToDomain() => new()
        {
            Id = Id,
            Title = Title,
            Artist = Artist,
            Album = Album,
            Duration = TimeSpan.FromSeconds(Math.Max(1, DurationSeconds)),
            MoodTag = "Playlist",
            SourceId = SourceId,
            ArtworkUrl = ArtworkUrl,
            LocalFilePath = LocalFilePath,
            DirectStreamUrl = DirectStreamUrl,
            AccentHex = AccentHex,
            CoverStartHex = CoverStartHex,
            CoverEndHex = CoverEndHex,
            Monogram = Monogram,
            QualityLabel = QualityLabel
        };
    }
}

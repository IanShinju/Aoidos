using System.Text.Json;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Persists tracks liked/unliked directly inside Aoidos in %LocalAppData%\Aoidos\liked-tracks.json,
/// so the unified "Curtidas" playlist stays 100% instant and synchronized across restarts.
/// </summary>
public sealed class LikedTracksStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly object _lock = new();
    private List<Track>? _likedTracks;
    private HashSet<string>? _unlikedIds;

    public LikedTracksStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "liked-tracks.json");
    }

    public IReadOnlyList<Track> LoadLikedTracks()
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _likedTracks!.ToList();
        }
    }

    public bool IsExplicitlyLiked(string trackId)
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _likedTracks!.Any(t => t.Id.Equals(trackId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool IsExplicitlyUnliked(string trackId)
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _unlikedIds!.Contains(trackId);
        }
    }

    public bool Toggle(Track track)
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            var existingIdx = _likedTracks!.FindIndex(t => t.Id.Equals(track.Id, StringComparison.OrdinalIgnoreCase));
            bool nowLiked;

            if (existingIdx >= 0 || track.IsLiked)
            {
                if (existingIdx >= 0)
                    _likedTracks.RemoveAt(existingIdx);
                _unlikedIds!.Add(track.Id);
                track.IsLiked = false;
                nowLiked = false;
            }
            else
            {
                _unlikedIds!.Remove(track.Id);
                track.IsLiked = true;
                _likedTracks.Insert(0, track);
                nowLiked = true;
            }

            PersistLocked();
            return nowLiked;
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_likedTracks is not null && _unlikedIds is not null)
            return;

        _likedTracks = [];
        _unlikedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (!File.Exists(_filePath))
                return;

            var json = File.ReadAllText(_filePath);
            var dto = JsonSerializer.Deserialize<LikedStoreDto>(json);
            if (dto is null)
                return;

            foreach (var t in dto.Tracks)
            {
                var trk = t.ToDomain();
                trk.IsLiked = true;
                _likedTracks.Add(trk);
            }

            foreach (var id in dto.UnlikedIds)
                _unlikedIds.Add(id);
        }
        catch { }
    }

    private void PersistLocked()
    {
        try
        {
            var dto = new LikedStoreDto
            {
                Tracks = _likedTracks!.Select(LikedTrackDto.FromDomain).ToList(),
                UnlikedIds = _unlikedIds!.ToList()
            };
            File.WriteAllText(_filePath, JsonSerializer.Serialize(dto, JsonOpts));
        }
        catch { }
    }

    private sealed class LikedStoreDto
    {
        public List<LikedTrackDto> Tracks { get; set; } = [];
        public List<string> UnlikedIds { get; set; } = [];
    }

    private sealed class LikedTrackDto
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public double DurationSeconds { get; set; } = 210;
        public string SourceId { get; set; } = "youtube-music";
        public string? ArtworkUrl { get; set; }
        public string? LocalFilePath { get; set; }
        public string? DirectStreamUrl { get; set; }
        public string AccentHex { get; set; } = "#D4A574";
        public string CoverStartHex { get; set; } = "#2B323D";
        public string CoverEndHex { get; set; } = "#101318";
        public string Monogram { get; set; } = "AO";
        public string QualityLabel { get; set; } = "YT Music";

        public static LikedTrackDto FromDomain(Track t) => new()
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
            MoodTag = "Curtidas",
            SourceId = SourceId,
            ArtworkUrl = ArtworkUrl,
            LocalFilePath = LocalFilePath,
            DirectStreamUrl = DirectStreamUrl,
            AccentHex = AccentHex,
            CoverStartHex = CoverStartHex,
            CoverEndHex = CoverEndHex,
            Monogram = Monogram,
            QualityLabel = QualityLabel,
            IsLiked = true
        };
    }
}

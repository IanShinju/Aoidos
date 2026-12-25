using Aoidos.Core.Models;

namespace Aoidos.Core.Providers;

/// <summary>
/// Offline Local Music Library provider scanning MP3, FLAC, M4A, WAV, OPUS, and OGG files
/// from user-configured folders (and default Windows Music folder). Zero account or internet required.
/// </summary>
public sealed class LocalMusicProvider : IMusicSourceProvider
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".m4a", ".wav", ".opus", ".ogg", ".aac" };

    private static readonly string[] PaletteStarts = ["#23332F", "#2B323D", "#352A21", "#252D3C", "#2F2835"];
    private static readonly string[] PaletteEnds = ["#0E1414", "#101318", "#14100E", "#0E1218", "#130F16"];
    private static readonly string[] PaletteAccents = ["#7FA89B", "#D4A574", "#8FA4BC", "#C79B7A", "#93A89E"];

    private readonly UserPreferences _prefs;
    private readonly HashSet<string> _likedIds = [];
    private List<Track> _tracks = [];
    private List<Playlist> _playlists = [];
    private bool _scanned;

    public LocalMusicProvider(UserPreferences prefs)
    {
        _prefs = prefs;
    }

    public string ProviderId => "local";
    public string DisplayName => "Biblioteca local";
    public string Subtitle => _tracks.Count > 0 ? $"{_tracks.Count} arquivos offline" : "FLAC, MP3, M4A, WAV, Opus";
    public bool RequiresAccount => false;
    public bool IsReady => true;

    public void InvalidateScan()
    {
        _scanned = false;
    }

    public string? TryFindMatchingLocalFile(string title, string artist)
    {
        if (!_scanned && _prefs.LocalMusicFolders.Count == 0)
            return null;

        EnsureScanned();
        if (_tracks.Count == 0)
            return null;

        var cleanTitle = title.Trim();
        var cleanArtist = artist.Split([',', '&', '•'], StringSplitOptions.TrimEntries)[0];

        foreach (var t in _tracks)
        {
            if (!string.IsNullOrEmpty(t.LocalFilePath) &&
                t.Title.Equals(cleanTitle, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(cleanArtist) ||
                 t.Artist.Contains(cleanArtist, StringComparison.OrdinalIgnoreCase)))
            {
                if (File.Exists(t.LocalFilePath))
                    return t.LocalFilePath;
            }
        }

        return null;
    }

    private void EnsureScanned()
    {
        if (_scanned)
            return;

        _scanned = true;
        var folders = _prefs.LocalMusicFolders
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (folders.Count == 0)
        {
            var defaultMusic = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (!string.IsNullOrWhiteSpace(defaultMusic) && Directory.Exists(defaultMusic))
                folders.Add(defaultMusic);
        }

        var found = new List<Track>();
        foreach (var folder in folders)
        {
            try
            {
                var files = Directory.EnumerateFiles(folder, "*.*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MaxRecursionDepth = 5
                })
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f)))
                .Take(400);

                foreach (var file in files)
                {
                    var track = ReadTrackMetadata(file);
                    if (track is not null)
                        found.Add(track);
                }
            }
            catch { }
        }

        _tracks = found;
        BuildPlaylistsFromFoldersAndAlbums();
    }

    private Track? ReadTrackMetadata(string filePath)
    {
        try
        {
            var ext = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            string title = fileName;
            string artist = "Artista local";
            string album = Path.GetFileName(Path.GetDirectoryName(filePath)) ?? "Biblioteca local";
            var duration = TimeSpan.FromSeconds(180);

            if (fileName.Contains(" - "))
            {
                var parts = fileName.Split(" - ", 2, StringSplitOptions.TrimEntries);
                artist = parts[0];
                title = parts[1];
            }

            try
            {
                using var tagFile = TagLib.File.Create(filePath);
                if (!string.IsNullOrWhiteSpace(tagFile.Tag.Title))
                    title = tagFile.Tag.Title.Trim();
                if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstPerformer))
                    artist = tagFile.Tag.FirstPerformer.Trim();
                else if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstAlbumArtist))
                    artist = tagFile.Tag.FirstAlbumArtist.Trim();
                if (!string.IsNullOrWhiteSpace(tagFile.Tag.Album))
                    album = tagFile.Tag.Album.Trim();
                if (tagFile.Properties.Duration > TimeSpan.Zero)
                    duration = tagFile.Properties.Duration;
            }
            catch
            {
                // Keep clean filename fallback if file has no tags
            }

            var id = $"local-{Math.Abs(filePath.GetHashCode()):X8}";
            var hash = Math.Abs(id.GetHashCode());

            return new Track
            {
                Id = id,
                Title = title,
                Artist = artist,
                Album = album,
                Duration = duration,
                PlayCount = 0,
                IsLiked = _likedIds.Contains(id),
                MoodTag = "Local",
                LocalFilePath = filePath,
                SourceId = ProviderId,
                AccentHex = PaletteAccents[hash % PaletteAccents.Length],
                CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
                CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
                Monogram = MakeMonogram(title),
                QualityLabel = $"{ext} · Local"
            };
        }
        catch
        {
            return null;
        }
    }

    private void BuildPlaylistsFromFoldersAndAlbums()
    {
        var playlists = new List<Playlist>();

        if (_tracks.Count > 0)
        {
            playlists.Add(new Playlist
            {
                Id = "local-all",
                Title = "Todas as músicas locais",
                Subtitle = $"{_tracks.Count} faixas offline",
                Description = "Arquivos de áudio encontrados nas suas pastas locais.",
                Category = "Biblioteca local",
                Tracks = _tracks,
                AccentHex = "#7FA89B",
                CoverStartHex = "#1E3631",
                CoverEndHex = "#101417",
                Monogram = "LC"
            });

            var byAlbum = _tracks
                .GroupBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= 2)
                .OrderByDescending(g => g.Count())
                .Take(12);

            foreach (var group in byAlbum)
            {
                var first = group.First();
                var list = group.ToList();
                playlists.Add(new Playlist
                {
                    Id = $"local-alb-{Math.Abs(group.Key.GetHashCode()):X6}",
                    Title = group.Key,
                    Subtitle = $"{list.Count} faixas · {first.Artist}",
                    Description = $"Álbum/pasta local com {list.Count} faixas.",
                    Category = "Pasta / Álbum",
                    Tracks = list,
                    AccentHex = first.AccentHex,
                    CoverStartHex = first.CoverStartHex,
                    CoverEndHex = first.CoverEndHex,
                    Monogram = MakeMonogram(group.Key)
                });
            }
        }

        _playlists = playlists;
    }

    public Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        EnsureScanned();

        IReadOnlyList<HomeSection> sections =
        [
            new HomeSection
            {
                Id = "local-quick",
                Title = "Suas faixas locais",
                Subtitle = _tracks.Count > 0
                    ? $"{_tracks.Count} arquivos offline prontos (0 ms · sem assinatura)"
                    : "Adicione uma pasta de músicas em Fontes para ouvir offline",
                Layout = HomeSectionLayout.QuickPicksGrid,
                Tracks = _tracks.Take(8).ToList()
            },
            new HomeSection
            {
                Id = "local-albums",
                Title = "Pastas e álbuns locais",
                Subtitle = "Organizados automaticamente do seu disco",
                Layout = HomeSectionLayout.PlaylistCarousel,
                Playlists = _playlists
            },
            new HomeSection
            {
                Id = "local-list",
                Title = "Catálogo offline",
                Subtitle = "Reprodução direta sem internet",
                Layout = HomeSectionLayout.RankedTrackList,
                Tracks = _tracks.Take(12).ToList()
            }
        ];

        return Task.FromResult(sections);
    }

    public Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        EnsureScanned();
        return Task.FromResult<IReadOnlyList<Playlist>>(_playlists);
    }

    public Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
        EnsureScanned();
        return Task.FromResult(_playlists.FirstOrDefault(p => p.Id == playlistId));
    }

    public Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default)
    {
        EnsureScanned();
        return Task.FromResult<IReadOnlyList<Track>>(_tracks.Take(50).ToList());
    }

    public Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default)
    {
        EnsureScanned();
        return Task.FromResult<IReadOnlyList<Track>>(_tracks.Where(t => t.IsLiked).ToList());
    }

    public Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default)
    {
        EnsureScanned();
        return Task.FromResult<IReadOnlyList<Track>>(_tracks.Take(20).ToList());
    }

    public Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        EnsureScanned();
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
            return Task.FromResult(new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>()));

        var matching = _tracks.Where(t =>
            t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            t.Album.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var pls = _playlists.Where(p => p.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        return Task.FromResult(new SearchResult(q, matching.FirstOrDefault(), matching, pls));
    }

    public Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default)
    {
        EnsureScanned();
        IReadOnlyList<Track> next = _tracks
            .Where(t => t.Id != seedTrack.Id)
            .OrderByDescending(t => t.Artist.Equals(seedTrack.Artist, StringComparison.OrdinalIgnoreCase))
            .ThenBy(_ => Random.Shared.Next())
            .Take(15)
            .ToList();
        return Task.FromResult(next);
    }

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default)
    {
        var track = _tracks.FirstOrDefault(t => t.Id == trackId);
        if (track is null)
            return Task.FromResult(false);

        track.IsLiked = !track.IsLiked;
        if (track.IsLiked) _likedIds.Add(trackId);
        else _likedIds.Remove(trackId);
        return Task.FromResult(track.IsLiked);
    }

    private static string MakeMonogram(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
            return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";
        return title.Length >= 2 ? title[..2].ToUpperInvariant() : title.ToUpperInvariant();
    }
}

using System.Text.Json.Nodes;
using Aoidos.Core.Models;

namespace Aoidos.Core.Providers;

/// <summary>
/// Free, open, zero-login music provider powered by the public Audius API (https://api.audius.co).
/// Allows anyone to stream music for free in Aoidos with zero account or subscription required.
/// </summary>
public sealed class AudiusMusicProvider : IMusicSourceProvider, IDisposable
{
    private const string ApiBase = "https://api.audius.co";
    private const string AppName = "Aoidos";

    private static readonly string[] PaletteStarts = ["#262E3E", "#23332F", "#382C22", "#332833", "#2A3538"];
    private static readonly string[] PaletteEnds = ["#0F1218", "#0E1414", "#141110", "#141016", "#0F1416"];
    private static readonly string[] PaletteAccents = ["#8FA4BC", "#7FA89B", "#D4A574", "#A49BBF", "#C79B7A"];

    private readonly HttpClient _http;
    private readonly HashSet<string> _likedIds = [];
    private List<Track> _cachedTrending = [];
    private List<Playlist> _cachedPlaylists = [];

    public AudiusMusicProvider()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 2
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri(ApiBase),
            Timeout = TimeSpan.FromSeconds(14)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Aoidos/0.3");
    }

    public string ProviderId => "audius";
    public string DisplayName => "Audius (Grátis · Aberto)";
    public string Subtitle => "Streaming livre sem conta nem assinatura";
    public bool RequiresAccount => false;
    public bool IsReady => true;

    public async Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default)
    {
        var trending = await GetMostPlayedAsync(ct);
        var playlists = await GetUserPlaylistsAsync(ct);

        IReadOnlyList<HomeSection> sections =
        [
            new HomeSection
            {
                Id = "audius-quick",
                Title = "Em alta no Audius",
                Subtitle = "Música independente grátis · sem conta ou assinatura",
                Layout = HomeSectionLayout.QuickPicksGrid,
                Tracks = trending.Take(8).ToList()
            },
            new HomeSection
            {
                Id = "audius-playlists",
                Title = "Playlists abertas em destaque",
                Subtitle = "Curadoria comunitária no Audius",
                Layout = HomeSectionLayout.PlaylistCarousel,
                Playlists = playlists.Take(10).ToList()
            },
            new HomeSection
            {
                Id = "audius-top",
                Title = "Mais ouvidas (Aberto)",
                Subtitle = "Faixas com mais reproduções no Audius",
                Layout = HomeSectionLayout.RankedTrackList,
                Tracks = trending.Skip(8).Take(8).ToList()
            }
        ];

        return sections;
    }

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default)
    {
        if (_cachedPlaylists.Count > 0)
            return _cachedPlaylists;

        try
        {
            var raw = await _http.GetStringAsync($"/v1/playlists/trending?limit=12&app_name={AppName}", ct);
            var root = JsonNode.Parse(raw);
            var data = root?["data"]?.AsArray();
            var list = new List<Playlist>();

            if (data is not null)
            {
                foreach (var item in data)
                {
                    if (item is not JsonObject obj) continue;
                    var pl = ParsePlaylist(obj);
                    if (pl is not null) list.Add(pl);
                }
            }

            _cachedPlaylists = list;
            return list;
        }
        catch
        {
            return Array.Empty<Playlist>();
        }
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default)
    {
        var existing = _cachedPlaylists.FirstOrDefault(p => p.Id == playlistId);
        try
        {
            var raw = await _http.GetStringAsync($"/v1/playlists/{Uri.EscapeDataString(playlistId)}/tracks?app_name={AppName}", ct);
            var root = JsonNode.Parse(raw);
            var data = root?["data"]?.AsArray();
            var tracks = new List<Track>();

            if (data is not null)
            {
                foreach (var item in data)
                {
                    if (item is JsonObject obj && ParseTrack(obj) is { } track)
                        tracks.Add(track);
                }
            }

            return new Playlist
            {
                Id = playlistId,
                Title = existing?.Title ?? "Playlist Audius",
                Subtitle = existing?.Subtitle ?? "Audius Aberto",
                Description = existing?.Description ?? "Playlist aberta da comunidade Audius.",
                Category = "Audius · Grátis",
                Tracks = tracks,
                ArtworkUrl = existing?.ArtworkUrl,
                AccentHex = existing?.AccentHex ?? "#7FA89B",
                CoverStartHex = existing?.CoverStartHex ?? "#23332F",
                CoverEndHex = existing?.CoverEndHex ?? "#0E1414",
                Monogram = existing?.Monogram ?? "AU"
            };
        }
        catch
        {
            return existing;
        }
    }

    public async Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default)
    {
        if (_cachedTrending.Count > 0)
            return _cachedTrending;

        try
        {
            var raw = await _http.GetStringAsync($"/v1/tracks/trending?limit=20&app_name={AppName}", ct);
            var root = JsonNode.Parse(raw);
            var data = root?["data"]?.AsArray();
            var tracks = new List<Track>();

            if (data is not null)
            {
                foreach (var item in data)
                {
                    if (item is JsonObject obj && ParseTrack(obj) is { } track)
                        tracks.Add(track);
                }
            }

            _cachedTrending = tracks;
            return tracks;
        }
        catch
        {
            return Array.Empty<Track>();
        }
    }

    public Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Track>>(_cachedTrending.Where(t => t.IsLiked).ToList());

    public Task<IReadOnlyList<Track>> GetHistoryTracksAsync(CancellationToken ct = default) =>
        GetMostPlayedAsync(ct);

    public async Task<SearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
            return new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>());

        try
        {
            var raw = await _http.GetStringAsync($"/v1/tracks/search?query={Uri.EscapeDataString(q)}&limit=18&app_name={AppName}", ct);
            var root = JsonNode.Parse(raw);
            var data = root?["data"]?.AsArray();
            var tracks = new List<Track>();

            if (data is not null)
            {
                foreach (var item in data)
                {
                    if (item is JsonObject obj && ParseTrack(obj) is { } track)
                        tracks.Add(track);
                }
            }

            return new SearchResult(q, tracks.FirstOrDefault(), tracks, Array.Empty<Playlist>());
        }
        catch
        {
            return new SearchResult(q, null, Array.Empty<Track>(), Array.Empty<Playlist>());
        }
    }

    public async Task<IReadOnlyList<Track>> GetUpNextRadioAsync(Track seedTrack, CancellationToken ct = default)
    {
        var pool = await GetMostPlayedAsync(ct);
        return pool
            .Where(t => t.Id != seedTrack.Id)
            .OrderBy(_ => Random.Shared.Next())
            .Take(15)
            .ToList();
    }

    public Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default)
    {
        var track = _cachedTrending.FirstOrDefault(t => t.Id == trackId);
        if (track is null) return Task.FromResult(false);

        track.IsLiked = !track.IsLiked;
        if (track.IsLiked) _likedIds.Add(trackId);
        else _likedIds.Remove(trackId);
        return Task.FromResult(track.IsLiked);
    }

    private Track? ParseTrack(JsonObject obj)
    {
        var id = obj["id"]?.GetValue<string>();
        var title = obj["title"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
            return null;

        var artist = obj["user"]?["name"]?.GetValue<string>() ?? "Artista Audius";
        var genre = obj["genre"]?.GetValue<string>() ?? "Independente";
        var durSec = obj["duration"]?.GetValue<int>() ?? 180;
        var plays = obj["play_count"]?.GetValue<int>() ?? 0;
        var art = obj["artwork"]?["480x480"]?.GetValue<string>()
                  ?? obj["artwork"]?["150x150"]?.GetValue<string>();

        var hash = Math.Abs(id.GetHashCode());
        return new Track
        {
            Id = $"audius-{id}",
            Title = title,
            Artist = artist,
            Album = genre,
            Duration = TimeSpan.FromSeconds(Math.Max(10, durSec)),
            PlayCount = plays,
            IsLiked = _likedIds.Contains($"audius-{id}"),
            MoodTag = "Audius",
            ArtworkUrl = art,
            DirectStreamUrl = $"{ApiBase}/v1/tracks/{Uri.EscapeDataString(id)}/stream?app_name={AppName}",
            SourceId = ProviderId,
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(title),
            QualityLabel = "MP3 320k · Livre"
        };
    }

    private Playlist? ParsePlaylist(JsonObject obj)
    {
        var id = obj["id"]?.GetValue<string>();
        var name = obj["playlist_name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            return null;

        var creator = obj["user"]?["name"]?.GetValue<string>() ?? "Audius";
        var desc = obj["description"]?.GetValue<string>() ?? $"Curadoria de {creator}";
        var art = obj["artwork"]?["480x480"]?.GetValue<string>()
                  ?? obj["artwork"]?["150x150"]?.GetValue<string>();
        var hash = Math.Abs(id.GetHashCode());

        return new Playlist
        {
            Id = id,
            Title = name,
            Subtitle = creator,
            Description = desc,
            Category = "Audius · Grátis",
            Tracks = Array.Empty<Track>(),
            ArtworkUrl = art,
            AccentHex = PaletteAccents[hash % PaletteAccents.Length],
            CoverStartHex = PaletteStarts[hash % PaletteStarts.Length],
            CoverEndHex = PaletteEnds[hash % PaletteEnds.Length],
            Monogram = MakeMonogram(name)
        };
    }

    private static string MakeMonogram(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
            return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";
        return title.Length >= 2 ? title[..2].ToUpperInvariant() : title.ToUpperInvariant();
    }

    public void Dispose() => _http.Dispose();
}

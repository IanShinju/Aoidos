using System.Text.Json;
using Aoidos.Core.Models;

namespace Aoidos.Core.Spotify;

/// <summary>When the lists were last read from Spotify, and whether the songs of every playlist came too.</summary>
public sealed record SpotifySyncInfo(DateTimeOffset SyncedAt, bool HasAllPlaylists);

public sealed record SpotifyHome(IReadOnlyList<HomeSection> Sections, IReadOnlyList<Track> Tracks);

/// <summary>
/// The user's Spotify library as of the last sync, in %LocalAppData%\Aoidos\spotify-library.
/// One file per playlist, so only the one being opened is loaded into memory.
/// </summary>
public sealed class SpotifyLibraryStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { IgnoreReadOnlyProperties = true };
    private readonly object _lock = new();
    private readonly string _directory;

    public SpotifyLibraryStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos",
            "spotify-library");
    }

    public SpotifySyncInfo? LoadInfo() => Load<SpotifySyncInfo>("sync");
    public void SaveInfo(SpotifySyncInfo info, CancellationToken ct) => Save("sync", info, ct);

    public IReadOnlyList<Playlist>? LoadPlaylists() => Load<List<Playlist>>("playlists");
    public void SavePlaylists(IReadOnlyList<Playlist> playlists, CancellationToken ct) => Save("playlists", playlists, ct);

    public IReadOnlyList<Track>? LoadLiked() => Load<List<Track>>("liked");
    public void SaveLiked(IReadOnlyList<Track> tracks, CancellationToken ct) => Save("liked", tracks, ct);

    public SpotifyHome? LoadHome() => Load<SpotifyHome>("home");
    public void SaveHome(SpotifyHome home, CancellationToken ct) => Save("home", home, ct);

    public Playlist? LoadPlaylist(string spotifyId) => IsSafeName(spotifyId) ? Load<Playlist>(PlaylistPrefix + spotifyId) : null;

    public void SavePlaylist(string spotifyId, Playlist playlist, CancellationToken ct)
    {
        if (IsSafeName(spotifyId))
            Save(PlaylistPrefix + spotifyId, playlist, ct);
    }

    /// <summary>Deletes the playlists that are no longer in the library.</summary>
    public void KeepOnly(IEnumerable<string> spotifyIds, CancellationToken ct)
    {
        var keep = spotifyIds.Select(id => PathFor(PlaylistPrefix + id)).ToHashSet(StringComparer.Ordinal);
        lock (_lock)
        {
            if (ct.IsCancellationRequested || !Directory.Exists(_directory))
                return;

            foreach (var file in Directory.EnumerateFiles(_directory, PlaylistPrefix + "*.json").Where(f => !keep.Contains(f)).ToList())
                TryDelete(file);
        }
    }

    /// <summary>Forgets everything. Cancel a running sync first: nothing is written once its token is cancelled.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (!Directory.Exists(_directory))
                return;

            foreach (var file in Directory.EnumerateFiles(_directory).ToList())
                TryDelete(file);
        }
    }

    private const string PlaylistPrefix = "playlist-";

    private static bool IsSafeName(string spotifyId) => spotifyId.Length > 0 && spotifyId.All(char.IsAsciiLetterOrDigit);

    private string PathFor(string name) => Path.Combine(_directory, $"{name}.json");

    private T? Load<T>(string name) where T : class
    {
        lock (_lock)
        {
            try
            {
                var path = PathFor(name);
                if (!File.Exists(path))
                    return null;

                using var stream = File.OpenRead(path);
                return JsonSerializer.Deserialize<T>(stream, JsonOpts);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Unreadable or older format: the next sync rewrites it
                return null;
            }
        }
    }

    private void Save<T>(string name, T value, CancellationToken ct)
    {
        lock (_lock)
        {
            ct.ThrowIfCancellationRequested();

            // Write aside and swap, so closing the app mid-write never leaves a truncated file
            Directory.CreateDirectory(_directory);
            var path = PathFor(name);
            var temp = path + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, value, JsonOpts);
            File.Move(temp, path, overwrite: true);
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

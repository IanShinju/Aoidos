using System.Text.Json;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Remembers which YouTube recording plays for each song from another service, in %LocalAppData%\Aoidos\youtube-versions.json.
/// A song is then looked up once a month instead of every time the app opens, and starts without waiting for a search.
/// </summary>
public sealed class YouTubeVersionStore
{
    public sealed record Version(string VideoId, string Title, string Artist, DateTime FoundAt);

    // Videos do get taken down, so an answer is not kept forever
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private readonly object _sync = new();
    private readonly string _path;
    private Dictionary<string, Version>? _versions;

    public YouTubeVersionStore(string? directory = null)
    {
        directory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "youtube-versions.json");
    }

    public Version? Find(string trackId)
    {
        lock (_sync)
            return Load().TryGetValue(trackId, out var version) && IsFresh(version) ? version : null;
    }

    public Version Save(string trackId, Track found)
    {
        var version = new Version(found.Id, found.Title, found.Artist, DateTime.UtcNow);
        lock (_sync)
        {
            Load()[trackId] = version;
            try
            {
                // Write aside and swap, so closing the app mid-write never leaves a truncated file
                var temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_versions));
                File.Move(temp, _path, overwrite: true);
            }
            catch { }
        }

        return version;
    }

    private Dictionary<string, Version> Load()
    {
        if (_versions is not null)
            return _versions;

        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, Version>>(File.ReadAllText(_path)) ?? [];
            _versions = saved.Where(v => IsFresh(v.Value)).ToDictionary(v => v.Key, v => v.Value);
        }
        catch
        {
            // Missing or unreadable: songs are simply looked up again
            _versions = [];
        }

        return _versions;
    }

    private static bool IsFresh(Version version) => DateTime.UtcNow - version.FoundAt < Lifetime;
}

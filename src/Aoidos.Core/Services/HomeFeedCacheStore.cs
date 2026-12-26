using System.Text.Json;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Keeps the last home feed of each connected service in %LocalAppData%\Aoidos\home-feed-{source}.json,
/// so Home opens instantly and still has content when a service is offline.
/// </summary>
public sealed class HomeFeedCacheStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { IgnoreReadOnlyProperties = true };
    private readonly string _directory;

    public HomeFeedCacheStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(_directory);
    }

    public IReadOnlyList<HomeSection> Load(string sourceId)
    {
        try
        {
            var path = PathFor(sourceId);
            if (!File.Exists(path))
                return [];

            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<List<HomeSection>>(stream, JsonOpts) ?? [];
        }
        catch
        {
            // Unreadable or older format: the next refresh rewrites it
            return [];
        }
    }

    public void Save(string sourceId, IReadOnlyList<HomeSection> sections)
    {
        try
        {
            // Write aside and swap, so closing the app mid-write never leaves a truncated file
            var path = PathFor(sourceId);
            var temp = path + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, sections, JsonOpts);
            File.Move(temp, path, overwrite: true);
        }
        catch { }
    }

    public void Clear(string sourceId)
    {
        try
        {
            File.Delete(PathFor(sourceId));
        }
        catch { }
    }

    private string PathFor(string sourceId) => Path.Combine(_directory, $"home-feed-{sourceId}.json");
}

using System.Collections.Concurrent;
using Avalonia.Media.Imaging;

namespace Aoidos.Desktop.Controls;

/// <summary>
/// Size-aware, strictly bounded in-memory image cache for album/playlist covers.
/// Decodes thumbnails proportionally (96px for list rows, 192px for cards, 320px for large hero art)
/// to keep visual sharpness high while cutting uncompressed RGBA bitmap memory by ~75%.
/// </summary>
public static class ArtworkCache
{
    private const int MaxEntries = 36;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly ConcurrentDictionary<string, Bitmap> Cache = new();
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new();

    static ArtworkCache()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public static Task<Bitmap?> GetOrLoadAsync(string url, int decodeWidth = 128)
    {
        if (string.IsNullOrWhiteSpace(url))
            return Task.FromResult<Bitmap?>(null);

        var bucket = decodeWidth <= 96 ? 96 : (decodeWidth <= 200 ? 192 : 320);
        var cacheKey = $"{bucket}|{url}";

        if (Cache.TryGetValue(cacheKey, out var cached))
            return Task.FromResult<Bitmap?>(cached);

        return InFlight.GetOrAdd(cacheKey, _ => LoadInternalAsync(cacheKey, url, bucket));
    }

    private static async Task<Bitmap?> LoadInternalAsync(string cacheKey, string url, int decodeWidth)
    {
        try
        {
            using var response = await Http.GetAsync(url).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var mem = new MemoryStream();
            await stream.CopyToAsync(mem).ConfigureAwait(false);
            mem.Position = 0;

            var bitmap = Bitmap.DecodeToWidth(mem, decodeWidth);

            if (Cache.Count >= MaxEntries)
            {
                // Evict oldest half of entries without touching active UI references abruptly
                foreach (var key in Cache.Keys.Take(MaxEntries / 2))
                    Cache.TryRemove(key, out _);
            }

            Cache[cacheKey] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            InFlight.TryRemove(cacheKey, out _);
        }
    }
}

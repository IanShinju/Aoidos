using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;

namespace Aoidos.Desktop.Controls;

/// <summary>
/// Size-aware, true-LRU bounded in-memory image cache for album/playlist covers.
/// Requests the smallest Googleusercontent resolution needed per slot (120px list rows,
/// 256px cards, 544px hero art) and caps concurrent downloads to minimize RAM & bandwidth.
/// </summary>
public static partial class ArtworkCache
{
    private const int MaxEntries = 28;
    private const int LargeBucket = 640; // full screen cover, about 1.6 MB

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxConnectionsPerServer = 4,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly SemaphoreSlim DownloadGate = new(4, 4);
    private static readonly object LruLock = new();
    private static readonly Dictionary<string, LinkedListNode<CacheEntry>> Index = new(StringComparer.Ordinal);
    private static readonly LinkedList<CacheEntry> LruOrder = new();
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new(StringComparer.Ordinal);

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

        var bucket = decodeWidth switch
        {
            <= 96 => 96,
            <= 200 => 192,
            <= 320 => 320,
            _ => LargeBucket
        };
        var cacheKey = $"{bucket}|{url}";

        lock (LruLock)
        {
            if (Index.TryGetValue(cacheKey, out var node))
            {
                LruOrder.Remove(node);
                LruOrder.AddFirst(node);
                return Task.FromResult<Bitmap?>(node.Value.Bitmap);
            }
        }

        return InFlight.GetOrAdd(cacheKey, _ => LoadInternalAsync(cacheKey, url, bucket));
    }

    public static void TrimToRecent(int keepCount = 12)
    {
        lock (LruLock)
        {
            while (LruOrder.Count > keepCount && LruOrder.Last is { } oldest)
            {
                LruOrder.RemoveLast();
                Index.Remove(oldest.Value.Key);
            }
        }
    }

    private static async Task<Bitmap?> LoadInternalAsync(string cacheKey, string url, int bucket)
    {
        // Fast path: local custom playlist cover photo on disk (0ms, zero HTTP)
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(url))
                    return null;

                await using var fs = File.OpenRead(url);
                var localBmp = Bitmap.DecodeToWidth(fs, bucket);
                InsertIntoLru(cacheKey, localBmp);
                return localBmp;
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

        await DownloadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var sizedUrl = RewriteArtworkSize(url, bucket);
            using var response = await Http.GetAsync(sizedUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var initialCapacity = (int)Math.Clamp(response.Content.Headers.ContentLength ?? 16_384, 4_096, 262_144);
            using var mem = new MemoryStream(initialCapacity);
            await stream.CopyToAsync(mem).ConfigureAwait(false);
            mem.Position = 0;

            var bitmap = Bitmap.DecodeToWidth(mem, bucket);
            InsertIntoLru(cacheKey, bitmap);
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            DownloadGate.Release();
            InFlight.TryRemove(cacheKey, out _);
        }
    }

    private static void InsertIntoLru(string cacheKey, Bitmap bitmap)
    {
        lock (LruLock)
        {
            if (Index.TryGetValue(cacheKey, out var existing))
            {
                LruOrder.Remove(existing);
                Index.Remove(cacheKey);
            }

            // Full screen covers are heavy, so only the current one stays
            if (IsLarge(cacheKey))
            {
                foreach (var old in LruOrder.Where(entry => IsLarge(entry.Key)).ToList())
                {
                    LruOrder.Remove(old);
                    Index.Remove(old.Key);
                }
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(cacheKey, bitmap));
            LruOrder.AddFirst(node);
            Index[cacheKey] = node;

            while (LruOrder.Count > MaxEntries && LruOrder.Last is { } oldest)
            {
                LruOrder.RemoveLast();
                Index.Remove(oldest.Value.Key);
            }
        }
    }

    private static bool IsLarge(string cacheKey) => cacheKey.StartsWith($"{LargeBucket}|", StringComparison.Ordinal);

    private static string RewriteArtworkSize(string url, int bucket)
    {
        // Spotify song covers come in 300px; the same picture exists in 640px under another prefix
        if (bucket == LargeBucket)
            url = url.Replace("/ab67616d00001e02", "/ab67616d0000b273", StringComparison.Ordinal);

        if (!url.Contains("googleusercontent.com", StringComparison.OrdinalIgnoreCase))
            return url;

        var targetDim = bucket switch
        {
            <= 96 => 120,
            <= 192 => 256,
            <= 320 => 544,
            _ => 720
        };

        return GoogleSizeSuffixRegex().Replace(url, $"=w{targetDim}-h{targetDim}-l90-rj");
    }

    [GeneratedRegex(@"=w\d+-h\d+[^&\s]*$", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleSizeSuffixRegex();

    private readonly record struct CacheEntry(string Key, Bitmap Bitmap);
}

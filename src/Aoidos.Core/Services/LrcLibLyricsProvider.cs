using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Real synced lyrics provider backed by the free, open LRCLIB API (https://lrclib.net).
/// Falls back to MockLyricsProvider only for offline mock tracks (id starting with "trk-").
/// </summary>
public sealed partial class LrcLibLyricsProvider : ILyricsProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly MockLyricsProvider _offlineFallback = new();
    private readonly ConcurrentDictionary<string, LyricsResult?> _cache = new();

    public LrcLibLyricsProvider()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 2
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://lrclib.net"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Aoidos/0.3 (https://github.com/IanShinju/Aoidos)");
    }

    public async Task<LyricsResult?> GetLyricsAsync(Track track, CancellationToken ct = default)
    {
        if (track.Id.StartsWith("trk-", StringComparison.OrdinalIgnoreCase))
            return await _offlineFallback.GetLyricsAsync(track, ct);

        if (_cache.TryGetValue(track.Id, out var cached))
            return cached;

        try
        {
            var cleanTitle = CleanTrackTitle(track.Title);
            var cleanArtist = CleanArtistName(track.Artist);

            // 1) Exact match endpoint (/api/get)
            var durationSec = (int)Math.Round(track.Duration.TotalSeconds);
            var getUrl = $"/api/get?track_name={Uri.EscapeDataString(cleanTitle)}&artist_name={Uri.EscapeDataString(cleanArtist)}";
            if (durationSec > 10)
                getUrl += $"&duration={durationSec}";

            var result = await TryFetchSingleAsync(track.Id, getUrl, ct);

            // 2) Broad search fallback (/api/search) if exact match missed
            if (result is null)
            {
                var query = $"{cleanTitle} {cleanArtist}".Trim();
                var searchUrl = $"/api/search?q={Uri.EscapeDataString(query)}";
                result = await TryFetchFromSearchAsync(track.Id, searchUrl, track.Duration, ct);
            }

            if (_cache.Count > 80)
                _cache.Clear();

            _cache[track.Id] = result;
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<LyricsResult?> TryFetchSingleAsync(string trackId, string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return ParseLrcLibElement(trackId, doc.RootElement);
    }

    private async Task<LyricsResult?> TryFetchFromSearchAsync(string trackId, string url, TimeSpan targetDuration, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            return null;

        // Prefer entries that have syncedLyrics and closest duration
        JsonElement? best = null;
        double bestScore = double.MaxValue;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var hasSynced = item.TryGetProperty("syncedLyrics", out var syncProp) &&
                            syncProp.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(syncProp.GetString());
            var hasPlain = item.TryGetProperty("plainLyrics", out var plainProp) &&
                           plainProp.ValueKind == JsonValueKind.String &&
                           !string.IsNullOrWhiteSpace(plainProp.GetString());

            if (!hasSynced && !hasPlain)
                continue;

            var dur = item.TryGetProperty("duration", out var durProp) && durProp.ValueKind == JsonValueKind.Number
                ? durProp.GetDouble()
                : targetDuration.TotalSeconds;

            var distance = targetDuration > TimeSpan.Zero ? Math.Abs(dur - targetDuration.TotalSeconds) : 0;
            var score = distance + (hasSynced ? 0 : 1000);
            if (score < bestScore)
            {
                bestScore = score;
                best = item;
            }
        }

        return best.HasValue ? ParseLrcLibElement(trackId, best.Value) : null;
    }

    private static LyricsResult? ParseLrcLibElement(string trackId, JsonElement el)
    {
        if (el.TryGetProperty("syncedLyrics", out var syncedProp) &&
            syncedProp.ValueKind == JsonValueKind.String)
        {
            var rawLrc = syncedProp.GetString();
            if (!string.IsNullOrWhiteSpace(rawLrc))
            {
                var lines = ParseLrcLines(rawLrc);
                if (lines.Count > 0)
                    return new LyricsResult(trackId, "LRCLIB · Sincronizado", true, lines);
            }
        }

        if (el.TryGetProperty("plainLyrics", out var plainProp) &&
            plainProp.ValueKind == JsonValueKind.String)
        {
            var rawPlain = plainProp.GetString();
            if (!string.IsNullOrWhiteSpace(rawPlain))
            {
                var lines = rawPlain
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(text => new LyricLine(TimeSpan.Zero, text))
                    .ToList();

                if (lines.Count > 0)
                    return new LyricsResult(trackId, "LRCLIB · Letra simples", false, lines);
            }
        }

        return null;
    }

    private static List<LyricLine> ParseLrcLines(string lrc)
    {
        var result = new List<LyricLine>();
        var rawLines = lrc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var raw in rawLines)
        {
            var matches = LrcTimestampRegex().Matches(raw);
            if (matches.Count == 0)
                continue;

            var text = LrcTimestampRegex().Replace(raw, string.Empty).Trim();
            var isInstrumental = string.IsNullOrWhiteSpace(text);
            if (isInstrumental)
                text = "♪";

            foreach (Match m in matches)
            {
                var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                var fracStr = m.Groups[3].Value;
                var ms = fracStr.Length == 2
                    ? int.Parse(fracStr, CultureInfo.InvariantCulture) * 10
                    : int.Parse(fracStr.PadRight(3, '0')[..3], CultureInfo.InvariantCulture);

                var ts = new TimeSpan(0, 0, min, sec, ms);
                result.Add(new LyricLine(ts, text, isInstrumental));
            }
        }

        result.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
        return result;
    }

    private static string CleanTrackTitle(string title)
    {
        // Strip "(feat. ...)", "(part. ...)", "[Official Video]", etc. for higher LRCLIB match rate
        var cleaned = FeaturingParenRegex().Replace(title, string.Empty);
        cleaned = BracketTagRegex().Replace(cleaned, string.Empty);
        return cleaned.Trim();
    }

    private static string CleanArtistName(string artist)
    {
        // Take primary artist before "&", ",", " e ", " feat."
        var split = artist.Split([" & ", ", ", " e ", " feat.", " ft.", " part."], StringSplitOptions.RemoveEmptyEntries);
        return split.Length > 0 ? split[0].Trim() : artist.Trim();
    }

    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]")]
    private static partial Regex LrcTimestampRegex();

    [GeneratedRegex(@"\s*[\(\[](?:feat\.?|ft\.?|part\.?|with\s+)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex FeaturingParenRegex();

    [GeneratedRegex(@"\s*[\(\[](?:official\s+.*|audio|lyric.*|remaster.*|explicit|clean)[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketTagRegex();

    public void Dispose() => _http.Dispose();
}

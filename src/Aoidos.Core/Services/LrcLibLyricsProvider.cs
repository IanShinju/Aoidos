using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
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
    // Beyond this the audio has an intro or a cut of its own, and the lines would light up at the wrong time
    private const double MaxSyncDifference = 5;

    private readonly HttpClient _http;
    private readonly Func<string, (string Title, string Artist)?>? _findPlayedVersion;
    private readonly MockLyricsProvider _offlineFallback = new();
    private readonly ConcurrentDictionary<string, LyricsResult?> _cache = new();

    /// <param name="findPlayedVersion">The title and artist another service gives to the song with this ID.</param>
    public LrcLibLyricsProvider(Func<string, (string Title, string Artist)?>? findPlayedVersion = null)
    {
        _findPlayedVersion = findPlayedVersion;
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

    public async Task<LyricsResult?> GetLyricsAsync(Track track, TimeSpan duration, CancellationToken ct = default)
    {
        if (track.Id.StartsWith("trk-", StringComparison.OrdinalIgnoreCase))
            return await _offlineFallback.GetLyricsAsync(track, duration, ct);

        var key = $"{track.Id}|{Math.Round(duration.TotalSeconds)}";
        if (_cache.TryGetValue(key, out var cached))
            return cached;

        var result = await FindAsync(track, duration, ct);
        if (_cache.Count > 80)
            _cache.Clear();

        // Only an answer is kept: when the service fails, an exception gets here instead
        _cache[key] = result;
        return result;
    }

    private async Task<LyricsResult?> FindAsync(Track track, TimeSpan duration, CancellationToken ct)
    {
        LyricsResult? secondBest = null;
        foreach (var wanted in NamesOf(track, duration))
        {
            var title = Uri.EscapeDataString(TrackMatcher.PlainTitle(wanted.Title));
            var artist = Uri.EscapeDataString(FirstArtist(wanted.Artist));
            var seconds = (int)Math.Round(duration.TotalSeconds);

            // Anyone can add entries, and popular songs have many without words. The two searches bring different ones.
            string[] urls =
            [
                $"/api/get?track_name={title}&artist_name={artist}&duration={seconds}",
                $"/api/search?q={title}%20{artist}",
                $"/api/search?track_name={title}&artist_name={artist}"
            ];

            foreach (var url in seconds > 10 ? urls : urls[1..])
            {
                using var answer = await GetJsonAsync(url, ct);
                if (answer is null)
                    continue;

                var entries = answer.RootElement.ValueKind == JsonValueKind.Array ? answer.RootElement.EnumerateArray().ToArray() : [answer.RootElement];
                if (Pick(wanted, entries) is not { } found)
                    continue;

                if (found.IsSynced)
                    return found;
                secondBest = Better(secondBest, found);
            }

            if (secondBest is { Lines.Count: > 0 })
                break;
        }

        return secondBest;
    }

    /// <summary>The names the song may be listed under, most likely first.</summary>
    private IEnumerable<Track> NamesOf(Track track, TimeSpan duration)
    {
        var names = new List<(string Title, string Artist)>();

        // On YouTube the uploader is often not the artist: "Don Toliver - No Pole [Slowed]", by "Late Hrz"
        var parts = track.SourceId == "spotify" ? [] : ArtistDashTitleRegex().Split(track.Title, 2);
        var hasBoth = parts.Length == 2 && parts.All(p => TrackMatcher.PlainTitle(p).Length > 0);
        if (hasBoth)
            names.Add((parts[1], parts[0]));

        names.Add((track.Title, track.Artist));
        if (hasBoth)
            names.Add((parts[0], OutsideBracketsRegex().Match(parts[1]).Value)); // "FIELD TRIP - Kanye West (From VULTURES 2)"

        if (_findPlayedVersion?.Invoke(track.Id) is { } version)
            names.Add(version);

        return names
            .DistinctBy(n => (TrackMatcher.PlainTitle(n.Title), FirstArtist(n.Artist).ToLowerInvariant()))
            .Select(n => new Track
            {
                Id = track.Id,
                Title = n.Title,
                Artist = n.Artist,
                Album = track.Album,
                Duration = duration,
                MoodTag = string.Empty,
                AccentHex = string.Empty,
                CoverStartHex = string.Empty,
                CoverEndHex = string.Empty,
                Monogram = string.Empty
            });
    }

    /// <summary>
    /// Synced lyrics made for this very recording, or else the words alone from another recording of the song.
    /// Lines lighting up at the wrong time are worse than none lighting up.
    /// </summary>
    private static LyricsResult? Pick(Track wanted, IEnumerable<JsonElement> entries)
    {
        LyricsResult? best = null;
        var bestRank = (Kind: 0, Title: 0, Closeness: double.MinValue);

        foreach (var entry in entries)
        {
            var song = ToTrack(entry);
            var titleScore = TrackMatcher.ScoreSong(wanted, song);
            if (titleScore < 50)
                continue;

            var difference = wanted.Duration > TimeSpan.Zero && song.Duration > TimeSpan.Zero
                ? Math.Abs((wanted.Duration - song.Duration).TotalSeconds)
                : 0;
            var isSameRecording = difference <= MaxSyncDifference && TrackMatcher.IsSameVariant(wanted, song);
            var synced = isSameRecording ? TextOf(entry, "syncedLyrics") : null;

            var kind = synced is not null ? 3
                : titleScore == 60 && (TextOf(entry, "plainLyrics") ?? TextOf(entry, "syncedLyrics")) is not null ? 2
                : isSameRecording && entry.TryGetProperty("instrumental", out var flag) && flag.ValueKind == JsonValueKind.True ? 1
                : 0;
            var rank = (kind, titleScore, -difference);
            if (kind == 0 || rank.CompareTo(bestRank) <= 0)
                continue;

            var result = kind == 1
                ? new LyricsResult(wanted.Id, "Música instrumental", false, [])
                : ToResult(wanted.Id, synced, entry);
            if (result is not null)
                (best, bestRank) = (result, rank);
        }

        return best;
    }

    private static LyricsResult? Better(LyricsResult? first, LyricsResult second) =>
        first is { Lines.Count: > 0 } ? first : second;

    private static LyricsResult? ToResult(string trackId, string? synced, JsonElement entry)
    {
        if (synced is not null && ParseLrcLines(synced) is { Count: > 0 } lines)
            return new LyricsResult(trackId, "LRCLIB · Sincronizado", true, lines);

        var plain = TextOf(entry, "plainLyrics")?
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(text => new LyricLine(TimeSpan.Zero, text))
                .ToList()
            ?? ParseLrcLines(TextOf(entry, "syncedLyrics") ?? string.Empty)
                .Select(line => line with { Timestamp = TimeSpan.Zero })
                .ToList();
        return plain.Count > 0 ? new LyricsResult(trackId, "LRCLIB · Sem sincronia", false, plain) : null;
    }

    private static Track ToTrack(JsonElement entry) => new()
    {
        Id = string.Empty,
        Title = TextOf(entry, "trackName") ?? string.Empty,
        Artist = TextOf(entry, "artistName") ?? string.Empty,
        Album = TextOf(entry, "albumName") ?? string.Empty,
        Duration = entry.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? TimeSpan.FromSeconds(d.GetDouble()) : TimeSpan.Zero,
        MoodTag = string.Empty,
        AccentHex = string.Empty,
        CoverStartHex = string.Empty,
        CoverEndHex = string.Empty,
        Monogram = string.Empty
    };

    private static string? TextOf(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    /// <summary>Null when the service does not have it. Throws <see cref="HttpRequestException"/> when it does not answer.</summary>
    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var wait = TimeSpan.FromSeconds(1);
            try
            {
                using var response = await _http.GetAsync(url, ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null;

                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(ct);
                    return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                }

                // The service asks for a pause when many songs are skipped in a row
                wait = response.Headers.RetryAfter?.Delta ?? wait;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
            }

            if (attempt == 3 || wait > TimeSpan.FromSeconds(20))
                throw new HttpRequestException("LRCLIB did not answer.");
            await Task.Delay(wait, ct);
        }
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

    private static string FirstArtist(string artist)
    {
        // Take primary artist before "&", ",", " e ", " feat."
        var split = artist.Split([" & ", ", ", " e ", " x ", " feat.", " ft.", " part."], StringSplitOptions.RemoveEmptyEntries);
        return split.Length > 0 ? split[0].Trim() : artist.Trim();
    }

    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]")]
    private static partial Regex LrcTimestampRegex();

    [GeneratedRegex(@"\s+[-–—]\s+")]
    private static partial Regex ArtistDashTitleRegex();

    [GeneratedRegex(@"^[^\(\[]*")]
    private static partial Regex OutsideBracketsRegex();

    public void Dispose() => _http.Dispose();
}

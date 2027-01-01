using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Aoidos.Core.Models;
using Aoidos.Core.Services;
using Aoidos.Core.YouTube;

namespace Aoidos.Audio.Engines;

/// <summary>
/// On-demand yt-dlp audio fetcher with persistent local disk cache (%LocalAppData%\Aoidos\cache\audio).
/// Once a track is cached locally, future plays are 0ms instant with ZERO yt-dlp invocations and ZERO network usage.
/// </summary>
public sealed class YtDlpStreamResolver
{
    private const long MaxCacheBytes = 1500L * 1024 * 1024; // 1.5 GB smart LRU cap

    private readonly LocalSessionStore _sessionStore = new();
    private readonly ConcurrentDictionary<string, Task<string>> _inFlight = new();
    private readonly string _cacheDir;
    private readonly string _tempDir;

    // Set when YouTube refuses or does not answer: insisting with every song of the queue would only make it last longer
    private sealed record Pause(string Reason, DateTime Until);
    private volatile Pause? _pause;

    public YtDlpStreamResolver()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");

        _cacheDir = Path.Combine(appData, "cache", "audio");
        _tempDir = Path.Combine(Path.GetTempPath(), "AoidosAudio");

        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_tempDir);
    }

    public string CacheDirectory => _cacheDir;

    /// <summary>Songs are only downloaded from YouTube with the user's own account.</summary>
    public bool CanDownload => _sessionStore.Load() is { IsValid: true };

    public static string SanitizeCacheKey(string rawId)
    {
        var sb = new StringBuilder(rawId.Length);
        foreach (var ch in rawId)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return sb.ToString();
    }

    public string? TryGetCachedFile(string videoId)
    {
        if (string.IsNullOrWhiteSpace(videoId))
            return null;

        var safeId = SanitizeCacheKey(videoId);
        foreach (var ext in new[] { "m4a", "mp4", "mp3", "webm", "opus" })
        {
            var path = Path.Combine(_cacheDir, $"{safeId}.{ext}");
            if (File.Exists(path) && new FileInfo(path).Length > 16_384)
            {
                try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
                return path;
            }
        }

        return null;
    }

    public bool IsInCacheDirectory(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        try
        {
            var fullFile = Path.GetFullPath(filePath);
            var fullCache = Path.GetFullPath(_cacheDir);
            if (!fullCache.EndsWith(Path.DirectorySeparatorChar))
                fullCache += Path.DirectorySeparatorChar;
            return fullFile.StartsWith(fullCache, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public void InvalidateFile(string? filePath)
    {
        if (!IsInCacheDirectory(filePath) || string.IsNullOrWhiteSpace(filePath))
            return;

        if (File.Exists(filePath))
        {
            try { File.Delete(filePath); } catch { }
        }
    }

    public void InvalidateCache(string videoId)
    {
        var safeId = SanitizeCacheKey(videoId);
        foreach (var ext in new[] { "m4a", "mp4", "mp3", "webm", "opus" })
        {
            var path = Path.Combine(_cacheDir, $"{safeId}.{ext}");
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    /// <summary>
    /// Returns local cached audio file if present; otherwise downloads via yt-dlp in a single pass
    /// and persists it into %LocalAppData%\Aoidos\cache\audio\.
    /// Deduplicates concurrent requests for the same track (e.g. preloader + user click).
    /// </summary>
    public Task<string> GetOrDownloadAsync(
        string videoId,
        Action<string>? onStatus = null,
        CancellationToken ct = default)
    {
        var cached = TryGetCachedFile(videoId);
        if (cached is not null)
            return Task.FromResult(cached);

        if (GetRefusal() is { } refusal)
            return Task.FromException<string>(refusal);

        var safeId = SanitizeCacheKey(videoId);
        var sharedTask = _inFlight.GetOrAdd(safeId, _ => DownloadInternalAsync(safeId, $"https://music.youtube.com/watch?v={videoId}", onStatus));
        return sharedTask.WaitAsync(ct);
    }

    /// <summary>
    /// Resolves and downloads a non-YouTube track (e.g. Spotify or imported playlist item) via a yt-dlp search
    /// and caches it locally under the track's own cache key for 0ms instant replay.
    /// </summary>
    public Task<string> GetOrDownloadByQueryAsync(
        Track track,
        Action<string>? onStatus = null,
        CancellationToken ct = default)
    {
        var cached = TryGetCachedFile(track.Id);
        if (cached is not null)
            return Task.FromResult(cached);

        if (GetRefusal() is { } refusal)
            return Task.FromException<string>(refusal);

        var safeId = SanitizeCacheKey(track.Id);
        var sharedTask = _inFlight.GetOrAdd(safeId, _ => FindAndDownloadAsync(track, safeId, onStatus));
        return sharedTask.WaitAsync(ct);
    }

    private async Task<string> FindAndDownloadAsync(Track track, string safeId, Action<string>? onStatus)
    {
        try
        {
            var version = await FindVersionAsync(track, onStatus).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Não encontrei a versão original desta música.");
            return await DownloadInternalAsync(safeId, $"https://music.youtube.com/watch?v={version.Id}", onStatus).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(safeId, out _);
        }
    }

    private async Task<Track?> FindVersionAsync(Track track, Action<string>? onStatus)
    {
        // A long list of guests, or a common title, can hide the song; its album brings it back
        var firstArtist = track.Artist.Split([',', '&', '•'], StringSplitOptions.TrimEntries)[0];
        string[] queries = [$"{track.Artist} - {track.Title}", $"{firstArtist} {track.Title} {track.Album}".Trim()];

        foreach (var query in queries)
        {
            if (TrackMatcher.FindBest(track, await SearchAsync(query, onStatus).ConfigureAwait(false)) is { } version)
                return version;
        }

        return null;
    }

    private async Task<IReadOnlyList<Track>> SearchAsync(string query, Action<string>? onStatus)
    {
        var ytDlpPath = await MediaTools.EnsureYtDlpAsync(onStatus, CancellationToken.None).ConfigureAwait(false);
        var (exitCode, stdout, _) = await RunProcessAsync(ytDlpPath,
        [
            "--no-warnings",
            "--no-check-certificates",
            "--encoding", "utf-8",
            "--flat-playlist",
            "--print", "%(id)s\t%(duration)s\t%(channel)s\t%(title)s",
            $"ytsearch10:{query}"
        ], CancellationToken.None).ConfigureAwait(false);

        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException(NotAnswering);

        return stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t', 4))
            .Where(parts => parts.Length == 4)
            .Select(parts => new Track
            {
                Id = parts[0],
                Title = parts[3],
                Artist = parts[2],
                Album = string.Empty,
                Duration = double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                    ? TimeSpan.FromSeconds(seconds)
                    : TimeSpan.Zero,
                MoodTag = string.Empty,
                AccentHex = string.Empty,
                CoverStartHex = string.Empty,
                CoverEndHex = string.Empty,
                Monogram = string.Empty
            })
            .ToList();
    }

    private async Task<string> DownloadInternalAsync(string safeId, string ytDlpTarget, Action<string>? onStatus)
    {
        string? cookieFile = null;
        try
        {
            var ytDlpPath = await MediaTools.EnsureYtDlpAsync(onStatus, CancellationToken.None).ConfigureAwait(false);
            var jsRuntime = await MediaTools.EnsureJsRuntimeAsync(onStatus, CancellationToken.None).ConfigureAwait(false);
            cookieFile = WriteTempNetscapeCookies();

            onStatus?.Invoke("Preparando áudio...");

            var stagingPrefix = Path.Combine(_tempDir, $"dl_{safeId}_{Guid.NewGuid():N}");
            var outTemplate = stagingPrefix + ".%(ext)s";

            // Prefer AAC in M4A/MP4 containers (MediaFoundation-native); sanitize DASH edit lists below.
            // 141 is AAC 256 kbps, offered to YouTube Premium accounts; everyone else gets 140, at 128 kbps.
            var args = new List<string>
            {
                "--no-playlist",
                "--no-warnings",
                "--no-check-certificates",
                "--js-runtimes", jsRuntime,
                "--remote-components", "ejs:github",
                "-f", "141/140/bestaudio[ext=m4a][protocol=https]/bestaudio[ext=m4a]/bestaudio[acodec^=mp4a][protocol=https]/bestaudio[ext=mp3]/18/best[ext=mp4][acodec!=none]/bestaudio/best",
                "--print", "after_move:filepath",
                "-o", outTemplate,
                ytDlpTarget
            };

            var (exitCode, stdout, stderr) = await RunProcessAsync(
                ytDlpPath,
                cookieFile is null ? args : [.. args, "--cookies", cookieFile],
                CancellationToken.None).ConfigureAwait(false);

            // An expired session can block songs that anyone can hear
            if (exitCode != 0 && cookieFile is not null)
                (exitCode, stdout, stderr) = await RunProcessAsync(ytDlpPath, args, CancellationToken.None).ConfigureAwait(false);

            var downloadedPath = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();

            if (exitCode != 0 || string.IsNullOrWhiteSpace(downloadedPath) || !File.Exists(downloadedPath))
            {
                throw new InvalidOperationException(ExplainFailure(stderr));
            }

            var ext = Path.GetExtension(downloadedPath).TrimStart('.');
            if (string.IsNullOrWhiteSpace(ext))
                ext = "m4a";

            if (ext.Equals("m4a", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals("mp4", StringComparison.OrdinalIgnoreCase))
            {
                Mp4DashSanitizer.NeutralizeFragmentedEditLists(downloadedPath);
            }

            var finalCachePath = Path.Combine(_cacheDir, $"{safeId}.{ext}");
            File.Move(downloadedPath, finalCachePath, overwrite: true);

            EnforceCacheSizeLimit();
            return finalCachePath;
        }
        finally
        {
            _inFlight.TryRemove(safeId, out _);
            if (cookieFile is not null)
            {
                // Persist rotated session cookies (e.g. __Secure-1PSIDTS / SIDCC) that yt-dlp wrote back
                SyncRotatedNetscapeCookiesBack(cookieFile);
                try { File.Delete(cookieFile); } catch { }
            }
        }
    }

    private const string NotAnswering = "O YouTube não respondeu. Tente de novo daqui a pouco.";

    private Exception? GetRefusal() =>
        !CanDownload ? new SignInRequiredException()
        : _pause is { } pause && DateTime.UtcNow < pause.Until ? new InvalidOperationException(pause.Reason)
        : null;

    private string ExplainFailure(string stderr)
    {
        bool Mentions(params string[] signs) => signs.Any(s => stderr.Contains(s, StringComparison.OrdinalIgnoreCase));

        if (Mentions("confirm you’re not a bot", "confirm you're not a bot"))
        {
            const string reason = "O YouTube recusou agora. Tente daqui a alguns minutos.";
            _pause = new Pause(reason, DateTime.UtcNow.AddMinutes(10));
            return reason;
        }

        if (Mentions("Failed to resolve", "getaddrinfo", "Connection refused", "timed out", "Network is unreachable", "HTTP Error 5"))
        {
            _pause = new Pause(NotAnswering, DateTime.UtcNow.AddSeconds(30));
            return NotAnswering;
        }

        var error = stderr
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
            ?? stderr.Trim();
        return string.IsNullOrWhiteSpace(error) ? "Falha ao baixar faixa." : error;
    }

    private void EnforceCacheSizeLimit()
    {
        try
        {
            var files = new DirectoryInfo(_cacheDir)
                .EnumerateFiles()
                .OrderBy(f => f.LastAccessTimeUtc)
                .ToList();

            long total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (total <= MaxCacheBytes)
                    break;

                total -= f.Length;
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }

    private string? WriteTempNetscapeCookies()
    {
        var session = _sessionStore.Load();
        if (session is null || !session.IsValid)
            return null;

        var map = session.ParseCookies();
        if (map.Count == 0)
            return null;

        var path = Path.Combine(_tempDir, $"ck_{Guid.NewGuid():N}.txt");
        var sb = new StringBuilder();
        sb.Append("# Netscape HTTP Cookie File\n");
        var expiry = DateTimeOffset.UtcNow.AddYears(1).ToUnixTimeSeconds();

        foreach (var (name, value) in map)
        {
            var secure = name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase)
                ? "TRUE"
                : "FALSE";

            sb.Append(".youtube.com\tTRUE\t/\t").Append(secure).Append('\t').Append(expiry).Append('\t')
              .Append(name).Append('\t').Append(value).Append('\n');
        }

        PrivateFile.Write(path, Encoding.UTF8.GetBytes(sb.ToString()));
        return path;
    }

    private void SyncRotatedNetscapeCookiesBack(string cookieFilePath)
    {
        try
        {
            if (!File.Exists(cookieFilePath))
                return;

            var session = _sessionStore.Load();
            if (session is null || !session.IsValid)
                return;

            var map = session.ParseCookies();
            var changed = false;
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            foreach (var rawLine in File.ReadLines(cookieFilePath))
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                    continue;

                var line = rawLine.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase)
                    ? rawLine["#HttpOnly_".Length..]
                    : rawLine;
                if (line.StartsWith('#'))
                    continue;

                var cols = line.Split('\t');
                if (cols.Length < 7)
                    continue;

                var domain = cols[0];
                if (!domain.Contains("youtube.com", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (long.TryParse(cols[4], out var exp) && exp > 0 && exp <= nowUnix)
                    continue;

                var name = cols[5].Trim();
                var value = cols[6].Trim();
                if (string.IsNullOrEmpty(name) ||
                    string.IsNullOrEmpty(value) ||
                    value.Equals("deleted", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!map.TryGetValue(name, out var existing) || existing != value)
                {
                    map[name] = value;
                    changed = true;
                }
            }

            if (changed)
            {
                session.CookieHeader = string.Join("; ", map.Select(kv => $"{kv.Key}={kv.Value}"));
                session.SavedAt = DateTimeOffset.UtcNow;
                _sessionStore.Save(session);
            }
        }
        catch { }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName,
        IEnumerable<string> args,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var a in args)
            psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Não foi possível iniciar yt-dlp.");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}

/// <summary>The song would have to come from YouTube and no account is connected.</summary>
public sealed class SignInRequiredException() : InvalidOperationException("Entre com sua conta do YouTube Music para baixar.");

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
    private const string OfficialDownloadUrl =
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const long MaxCacheBytes = 1500L * 1024 * 1024; // 1.5 GB smart LRU cap

    private readonly LocalSessionStore _sessionStore = new();
    private readonly ConcurrentDictionary<string, Task<string>> _inFlight = new();
    private readonly SemaphoreSlim _toolLock = new(1, 1);
    private readonly string _toolsDir;
    private readonly string _cacheDir;
    private readonly string _tempDir;

    public YtDlpStreamResolver()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");

        _toolsDir = Path.Combine(appData, "tools");
        _cacheDir = Path.Combine(appData, "cache", "audio");
        _tempDir = Path.Combine(Path.GetTempPath(), "AoidosAudio");

        Directory.CreateDirectory(_toolsDir);
        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_tempDir);
    }

    public string CacheDirectory => _cacheDir;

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

        var safeId = SanitizeCacheKey(track.Id);
        var sharedTask = _inFlight.GetOrAdd(safeId, _ => FindAndDownloadAsync(track, safeId, onStatus));
        return sharedTask.WaitAsync(ct);
    }

    private async Task<string> FindAndDownloadAsync(Track track, string safeId, Action<string>? onStatus)
    {
        try
        {
            var version = TrackMatcher.FindBest(track, await SearchAsync(track, onStatus).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Não encontrei a versão original desta música.");
            return await DownloadInternalAsync(safeId, $"https://music.youtube.com/watch?v={version.Id}", onStatus).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(safeId, out _);
        }
    }

    private async Task<IReadOnlyList<Track>> SearchAsync(Track track, Action<string>? onStatus)
    {
        var ytDlpPath = await EnsureYtDlpAsync(onStatus, CancellationToken.None).ConfigureAwait(false);
        var (_, stdout, _) = await RunProcessAsync(ytDlpPath,
        [
            "--no-warnings",
            "--no-check-certificates",
            "--encoding", "utf-8",
            "--flat-playlist",
            "--print", "%(id)s\t%(duration)s\t%(channel)s\t%(title)s",
            $"ytsearch10:{track.Artist} - {track.Title}"
        ], CancellationToken.None).ConfigureAwait(false);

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
            var ytDlpPath = await EnsureYtDlpAsync(onStatus, CancellationToken.None).ConfigureAwait(false);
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
                "--js-runtimes", "node",
                "--remote-components", "ejs:github",
                "-f", "141/140/bestaudio[ext=m4a][protocol=https]/bestaudio[ext=m4a]/bestaudio[acodec^=mp4a][protocol=https]/bestaudio[ext=mp3]/18/best[ext=mp4][acodec!=none]/bestaudio/best",
                "--print", "after_move:filepath",
                "-o", outTemplate
            };

            if (cookieFile is not null)
            {
                args.Add("--cookies");
                args.Add(cookieFile);
            }

            args.Add(ytDlpTarget);

            var (exitCode, stdout, stderr) = await RunProcessAsync(ytDlpPath, args, CancellationToken.None).ConfigureAwait(false);
            var downloadedPath = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();

            if (exitCode != 0 || string.IsNullOrWhiteSpace(downloadedPath) || !File.Exists(downloadedPath))
            {
                var errLine = stderr
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .LastOrDefault(l => l.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                    ?? stderr.Trim();
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(errLine) ? "Falha ao baixar faixa." : errLine);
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
                try { File.Delete(cookieFile); } catch { }
            }
        }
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

    private async Task<string> EnsureYtDlpAsync(Action<string>? onStatus, CancellationToken ct)
    {
        var localBin = Path.Combine(_toolsDir, "yt-dlp.exe");
        if (File.Exists(localBin))
            return localBin;

        await _toolLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(localBin))
                return localBin;

            onStatus?.Invoke("Baixando extrator (1ª vez)...");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Aoidos/0.1");
            var bytes = await http.GetByteArrayAsync(OfficialDownloadUrl, ct).ConfigureAwait(false);
            var tmp = localBin + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            File.Move(tmp, localBin, overwrite: true);
            return localBin;
        }
        finally
        {
            _toolLock.Release();
        }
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

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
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

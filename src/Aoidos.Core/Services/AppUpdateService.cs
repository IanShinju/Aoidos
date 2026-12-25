using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aoidos.Core.Services;

public sealed record UpdateReleaseInfo(
    string TagName,
    Version ParsedVersion,
    string Title,
    string ReleaseNotes,
    DateTimeOffset? PublishedAt,
    string HtmlUrl,
    string? InstallerDownloadUrl,
    string? InstallerFileName,
    bool IsUpdateAvailable);

/// <summary>
/// Lightweight, respectful GitHub Releases update checker & optional 1-click installer downloader.
/// Never forces updates — simply fetches release notes so the user decides whether to update.
/// </summary>
public sealed partial class AppUpdateService : IDisposable
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/IanShinju/Aoidos/releases/latest";

    private readonly HttpClient _http;

    public AppUpdateService()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 2,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"Aoidos/{CurrentVersionLabel}");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
    }

    public static Version CurrentVersion
    {
        get
        {
            var ver = Assembly.GetEntryAssembly()?.GetName().Version;
            return ver is null ? new Version(0, 7, 0) : new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
        }
    }

    public static string CurrentVersionLabel => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public async Task<UpdateReleaseInfo?> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(LatestReleaseApiUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tEl) ? tEl.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(tagName))
                return null;

            var parsed = ParseSemanticVersion(tagName);
            var title = root.TryGetProperty("name", out var nEl) && !string.IsNullOrWhiteSpace(nEl.GetString())
                ? nEl.GetString()!
                : $"Aoidos {tagName}";
            var rawBody = root.TryGetProperty("body", out var bEl) ? bEl.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var uEl)
                ? uEl.GetString() ?? "https://github.com/IanShinju/Aoidos/releases/latest"
                : "https://github.com/IanShinju/Aoidos/releases/latest";

            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out var pEl) &&
                pEl.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(pEl.GetString(), out var dt))
            {
                publishedAt = dt;
            }

            string? installerUrl = null;
            string? installerName = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    var dlUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                    if (string.IsNullOrWhiteSpace(dlUrl))
                        continue;

                    if (OperatingSystem.IsWindows() &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        installerUrl = dlUrl;
                        installerName = name;
                        break;
                    }
                }
            }

            var isNewer = parsed > CurrentVersion;
            var cleanNotes = FormatReleaseNotes(rawBody);

            return new UpdateReleaseInfo(
                tagName,
                parsed,
                title,
                cleanNotes,
                publishedAt,
                htmlUrl,
                installerUrl,
                installerName,
                isNewer);
        }
        catch
        {
            return null;
        }
    }

    public async Task<string?> DownloadInstallerAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.InstallerDownloadUrl))
            return null;

        var tempDir = Path.Combine(Path.GetTempPath(), "AoidosUpdate");
        Directory.CreateDirectory(tempDir);

        var safeName = string.IsNullOrWhiteSpace(release.InstallerFileName)
            ? $"Aoidos-Setup-{release.TagName}.exe"
            : release.InstallerFileName;
        var destPath = Path.Combine(tempDir, safeName);
        var partPath = destPath + ".part";

        using var dlHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        dlHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"Aoidos/{CurrentVersionLabel}");

        using var resp = await dlHttp.GetAsync(release.InstallerDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
        await using (var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var fs = File.Create(partPath))
        {
            var buffer = new byte[65_536];
            long received = 0;
            int read;
            while ((read = await net.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                if (totalBytes > 0)
                    progress?.Report(Math.Clamp((double)received / totalBytes * 100.0, 0, 100));
            }
        }

        File.Move(partPath, destPath, overwrite: true);
        progress?.Report(100);
        return destPath;
    }

    public static void LaunchInstaller(string installerPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
            UseShellExecute = true
        });
    }

    public static void OpenReleasePage(string url)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        });
    }

    private static Version ParseSemanticVersion(string tag)
    {
        var m = SemVerRegex().Match(tag);
        if (!m.Success)
            return new Version(0, 0, 0);

        int major = int.Parse(m.Groups[1].Value);
        int minor = int.Parse(m.Groups[2].Value);
        int patch = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        return new Version(major, minor, patch);
    }

    private static string FormatReleaseNotes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Melhorias de estabilidade, desempenho e novos recursos no Aoidos.";

        var cleaned = MarkdownLinkRegex().Replace(raw, "$1");
        cleaned = MarkdownHeaderRegex().Replace(cleaned, "$1");
        cleaned = cleaned.Replace("**", string.Empty).Replace("`", string.Empty).Trim();
        return cleaned;
    }

    [GeneratedRegex(@"v?(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^\)]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"^#{1,4}\s*(.+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownHeaderRegex();

    public void Dispose() => _http.Dispose();
}

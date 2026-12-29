using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Aoidos.Audio.Engines;

/// <summary>
/// The external programs behind playback, downloaded on first use to the app's own folder:
/// yt-dlp fetches songs, Deno runs the YouTube scripts yt-dlp depends on, and ffmpeg decodes the songs
/// where Windows Media Foundation does not exist.
/// </summary>
internal static class MediaTools
{
    private const string YtDlpReleases = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    private const string DenoReleases = "https://github.com/denoland/deno/releases/latest/download/";
    private const int OldestNodeSupported = 20;
    private const string FfmpegArchive =
        "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/ffmpeg-master-latest-{0}-gpl.tar.xz";

    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static readonly string ToolsDirectory = Directory.CreateDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aoidos", "tools")).FullName;

    private static bool IsArm => RuntimeInformation.OSArchitecture == Architecture.Arm64;

    private static string? _jsRuntime;

    /// <summary>Known after <see cref="EnsureFfmpegAsync"/>.</summary>
    public static string? FfmpegPath { get; private set; }

    public static Task<string> EnsureYtDlpAsync(Action<string>? onStatus, CancellationToken ct)
    {
        var path = Path.Combine(ToolsDirectory, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        var asset = OperatingSystem.IsWindows() ? "yt-dlp.exe"
            : OperatingSystem.IsMacOS() ? "yt-dlp_macos"
            : IsArm ? "yt-dlp_linux_aarch64"
            : "yt-dlp_linux";
        return EnsureAsync(path, "Baixando extrator (1ª vez)...", temp => DownloadAsync(YtDlpReleases + asset, temp, ct), onStatus, ct);
    }

    /// <summary>
    /// The JavaScript runtime for yt-dlp, in the form its --js-runtimes option takes. Without one, YouTube offers
    /// no audio at all to connected accounts.
    /// </summary>
    public static async Task<string> EnsureJsRuntimeAsync(Action<string>? onStatus, CancellationToken ct)
    {
        if (_jsRuntime is not null)
            return _jsRuntime;

        if (await HasSupportedNodeAsync(ct).ConfigureAwait(false))
            return _jsRuntime = "node";

        var program = OperatingSystem.IsWindows() ? "deno.exe" : "deno";
        var path = await EnsureAsync(
            Path.Combine(ToolsDirectory, program),
            "Baixando componente do YouTube (1ª vez)...",
            temp => DownloadDenoAsync(program, temp, ct),
            onStatus,
            ct).ConfigureAwait(false);
        return _jsRuntime = $"deno:{path}";
    }

    private static async Task<bool> HasSupportedNodeAsync(CancellationToken ct)
    {
        try
        {
            using var node = Process.Start(new ProcessStartInfo("node", "--version")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            var version = await node.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            return Version.TryParse(version.Trim().TrimStart('v'), out var parsed) && parsed.Major >= OldestNodeSupported;
        }
        catch (Win32Exception)
        {
            return false; // not installed
        }
    }

    private static async Task DownloadDenoAsync(string program, string destination, CancellationToken ct)
    {
        var system = OperatingSystem.IsWindows() ? "pc-windows-msvc"
            : OperatingSystem.IsMacOS() ? "apple-darwin"
            : "unknown-linux-gnu";
        var archive = destination + ".zip";
        try
        {
            await DownloadAsync($"{DenoReleases}deno-{(IsArm ? "aarch64" : "x86_64")}-{system}.zip", archive, ct).ConfigureAwait(false);
            using var zip = ZipFile.OpenRead(archive);
            zip.GetEntry(program)!.ExtractToFile(destination, overwrite: true);
        }
        finally
        {
            File.Delete(archive);
        }
    }

    /// <summary>Prefers the ffmpeg already installed on the system.</summary>
    public static async Task EnsureFfmpegAsync(Action<string>? onStatus, CancellationToken ct)
    {
        FfmpegPath ??= FindInPath("ffmpeg");
        if (FfmpegPath is not null)
            return;

        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Instale o ffmpeg para ouvir música neste sistema.");

        FfmpegPath = await EnsureAsync(
            Path.Combine(ToolsDirectory, "ffmpeg"),
            "Baixando decodificador de áudio (1ª vez)...",
            temp => DownloadFfmpegAsync(temp, ct),
            onStatus,
            ct).ConfigureAwait(false);
    }

    private static string? FindInPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, program))
            .FirstOrDefault(File.Exists);

    private static async Task<string> EnsureAsync(
        string path,
        string status,
        Func<string, Task> download,
        Action<string>? onStatus,
        CancellationToken ct)
    {
        if (File.Exists(path))
            return path;

        await Lock.WaitAsync(ct).ConfigureAwait(false);
        var temp = path + ".tmp";
        try
        {
            if (File.Exists(path))
                return path;

            onStatus?.Invoke(status);
            await download(temp).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, File.GetUnixFileMode(temp) | UnixFileMode.UserExecute);
            File.Move(temp, path, overwrite: true);
            return path;
        }
        finally
        {
            File.Delete(temp);
            Lock.Release();
        }
    }

    private static async Task DownloadAsync(string url, string path, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Aoidos");
        await using var source = await http.GetStreamAsync(url, ct).ConfigureAwait(false);
        await using var file = File.Create(path);
        await source.CopyToAsync(file, ct).ConfigureAwait(false);
    }

    private static async Task DownloadFfmpegAsync(string destination, CancellationToken ct)
    {
        var work = Directory.CreateTempSubdirectory("aoidos-ffmpeg-").FullName;
        try
        {
            var archive = Path.Combine(work, "ffmpeg.tar.xz");
            await DownloadAsync(string.Format(FfmpegArchive, IsArm ? "linuxarm64" : "linux64"), archive, ct).ConfigureAwait(false);

            // .NET cannot open .xz, but every desktop Linux has a tar that can
            using var tar = Process.Start("tar", ["-xJf", archive, "-C", work, "--strip-components=2", "--wildcards", "*/bin/ffmpeg"]);
            await tar.WaitForExitAsync(ct).ConfigureAwait(false);
            var extracted = Path.Combine(work, "ffmpeg");
            if (tar.ExitCode != 0 || !File.Exists(extracted))
                throw new InvalidOperationException("Não consegui extrair o ffmpeg. Instale-o pelo gerenciador de pacotes.");

            File.Copy(extracted, destination, overwrite: true);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }
}

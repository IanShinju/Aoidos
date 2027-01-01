using System.Diagnostics;

namespace Aoidos.Core.Services;

/// <summary>
/// Serializes background Aoidos.AuthHelper.exe spawns so silent refreshes
/// never contend on the shared %LocalAppData%\Aoidos\AuthProfile WebView2 user data folder.
/// </summary>
public static class AuthHelperRunner
{
    private static readonly SemaphoreSlim ProfileLock = new(1, 1);

    public static async Task<bool> RunSilentAsync(string arguments, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var helperPath = FindAuthHelperPath();
        if (helperPath is null)
            return false;

        await ProfileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = helperPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (proc is null)
                return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                return proc.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
                return false;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            ProfileLock.Release();
        }
    }

    public static string? FindAuthHelperPath()
    {
        var direct = Path.Combine(AppContext.BaseDirectory, "Aoidos.AuthHelper.exe");
        if (File.Exists(direct))
            return direct;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var srcDir = Path.Combine(dir.FullName, "src", "Aoidos.AuthHelper", "bin");
            if (Directory.Exists(srcDir))
            {
                var found = Directory
                    .EnumerateFiles(srcDir, "Aoidos.AuthHelper.exe", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (found is not null)
                    return found;
            }
            dir = dir.Parent;
        }
        return null;
    }
}

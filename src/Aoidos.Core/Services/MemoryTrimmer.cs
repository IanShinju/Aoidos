using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aoidos.Core.Services;

/// <summary>
/// Gently trims unused managed & native working set back to the OS after heavy navigation,
/// JSON bursts, or when hiding the window to the System Tray.
/// </summary>
public static class MemoryTrimmer
{
    private static long _lastTrimTick;
    private static int _trimScheduled;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    public static void ScheduleTrim(int delayMs = 800)
    {
        if (Interlocked.CompareExchange(ref _trimScheduled, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                    await Task.Delay(delayMs).ConfigureAwait(false);

                TrimWorkingSet();
            }
            finally
            {
                Volatile.Write(ref _trimScheduled, 0);
            }
        });
    }

    public static void TrimWorkingSet(bool force = false)
    {
        var now = Environment.TickCount64;
        var last = Volatile.Read(ref _lastTrimTick);
        if (!force && last > 0 && now - last < 4000)
            return;

        Volatile.Write(ref _lastTrimTick, now);

        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            if (OperatingSystem.IsWindows())
            {
                using var process = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(process.Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
        }
        catch
        {
            // Best-effort memory trim
        }
    }
}

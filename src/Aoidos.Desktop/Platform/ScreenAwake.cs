using System.Runtime.InteropServices;

namespace Aoidos.Desktop.Platform;

/// <summary>Keeps the screen from turning off, as video players do. Windows only; elsewhere it does nothing.</summary>
internal static class ScreenAwake
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x1;
    private const uint DisplayRequired = 0x2;

    /// <summary>Always call from the UI thread: Windows ties the request to the thread that made it.</summary>
    public static void Set(bool keepAwake)
    {
        if (OperatingSystem.IsWindows())
            SetThreadExecutionState(keepAwake ? Continuous | SystemRequired | DisplayRequired : Continuous);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}

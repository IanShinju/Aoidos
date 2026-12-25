using Avalonia;

namespace Aoidos.Desktop;

internal sealed class Program
{
    private const string MutexName = "Local\\Aoidos_SingleInstance_Mutex";
    private const string ActivateEventName = "Local\\Aoidos_Activate_Event";

    internal static EventWaitHandle? ActivateWaitHandle { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        using var singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Signal the already-running instance to restore/focus its window and exit immediately
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
                    existingEvent.Set();
                }
                catch { }
            }
            return;
        }

        EventWaitHandle? activateEvent = null;
        if (OperatingSystem.IsWindows())
        {
            activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            ActivateWaitHandle = activateEvent;
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            activateEvent?.Dispose();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 16 * 1024 * 1024 })
            .WithInterFont()
            .LogToTrace();
}

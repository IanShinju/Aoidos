using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Aoidos.Desktop.Platform;

/// <summary>
/// Registers native Windows global hardware media keys (Play/Pause, Next, Previous, Stop)
/// directly on the Avalonia Window HWND via Win32 RegisterHotKey (zero extra threads or heavy hooks).
/// Works globally even while gaming or minimized to the System Tray.
/// </summary>
public sealed class WindowsMediaKeyHook : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private const int IdPlayPause = 0xA001;
    private const int IdNext = 0xA002;
    private const int IdPrevious = 0xA003;
    private const int IdStop = 0xA004;

    private const uint VkMediaNextTrack = 0xB0;
    private const uint VkMediaPrevTrack = 0xB1;
    private const uint VkMediaStop = 0xB2;
    private const uint VkMediaPlayPause = 0xB3;

    private readonly Window _window;
    private readonly Action _onPlayPause;
    private readonly Action _onNext;
    private readonly Action _onPrevious;
    private readonly Action _onStop;
    private IntPtr _hwnd;
    private Win32Properties.CustomWndProcHookCallback? _callback;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public WindowsMediaKeyHook(
        Window window,
        Action onPlayPause,
        Action onNext,
        Action onPrevious,
        Action onStop)
    {
        _window = window;
        _onPlayPause = onPlayPause;
        _onNext = onNext;
        _onPrevious = onPrevious;
        _onStop = onStop;
    }

    public void Attach()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var handle = _window.TryGetPlatformHandle();
        if (handle is null || handle.Handle == IntPtr.Zero)
            return;

        _hwnd = handle.Handle;
        RegisterHotKey(_hwnd, IdPlayPause, ModNoRepeat, VkMediaPlayPause);
        RegisterHotKey(_hwnd, IdNext, ModNoRepeat, VkMediaNextTrack);
        RegisterHotKey(_hwnd, IdPrevious, ModNoRepeat, VkMediaPrevTrack);
        RegisterHotKey(_hwnd, IdStop, ModNoRepeat, VkMediaStop);

        _callback = WndProcHook;
        Win32Properties.AddWndProcHookCallback(_window, _callback);
    }

    private IntPtr WndProcHook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            switch (wParam.ToInt32())
            {
                case IdPlayPause:
                    _onPlayPause();
                    handled = true;
                    break;
                case IdNext:
                    _onNext();
                    handled = true;
                    break;
                case IdPrevious:
                    _onPrevious();
                    handled = true;
                    break;
                case IdStop:
                    _onStop();
                    handled = true;
                    break;
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (_callback is not null)
        {
            Win32Properties.RemoveWndProcHookCallback(_window, _callback);
            _callback = null;
        }

        if (_hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, IdPlayPause);
            UnregisterHotKey(_hwnd, IdNext);
            UnregisterHotKey(_hwnd, IdPrevious);
            UnregisterHotKey(_hwnd, IdStop);
            _hwnd = IntPtr.Zero;
        }
    }
}

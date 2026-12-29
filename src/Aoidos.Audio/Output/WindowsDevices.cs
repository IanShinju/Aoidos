using System.Runtime.InteropServices;
using Aoidos.Core.Models;
using NAudio.CoreAudioApi;

namespace Aoidos.Audio.Output;

internal static class WindowsDevices
{
    private const int DefaultDevice = -1;
    private const int QueryEndpointId = 0x0811; // DRV_QUERYFUNCTIONINSTANCEID
    private const int QueryEndpointIdSize = 0x0812; // DRV_QUERYFUNCTIONINSTANCEIDSIZE

    public static IReadOnlyList<AudioOutputDevice> List()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
            return [];

        using var systemDefault = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var devices = new List<AudioOutputDevice>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
                devices.Add(new AudioOutputDevice(device.ID, device.FriendlyName, device.ID == systemDefault.ID));
        }
        return devices;
    }

    /// <summary>Playback identifies devices by a number that changes as they come and go, so it is looked up each time.</summary>
    public static int FindNumber(string? deviceId)
    {
        if (deviceId is null)
            return DefaultDevice;

        for (int number = 0; number < waveOutGetNumDevs(); number++)
        {
            if (GetEndpointId(number) == deviceId)
                return number;
        }
        return DefaultDevice;
    }

    private static string? GetEndpointId(int number)
    {
        var size = Marshal.AllocHGlobal(sizeof(int));
        var text = IntPtr.Zero;
        try
        {
            if (waveOutMessage(number, QueryEndpointIdSize, size, IntPtr.Zero) != 0)
                return null;

            var bytes = Marshal.ReadInt32(size);
            text = Marshal.AllocHGlobal(bytes);
            return waveOutMessage(number, QueryEndpointId, text, bytes) == 0 ? Marshal.PtrToStringUni(text) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(size);
            Marshal.FreeHGlobal(text);
        }
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern int waveOutMessage(IntPtr device, int message, IntPtr parameter1, IntPtr parameter2);
}

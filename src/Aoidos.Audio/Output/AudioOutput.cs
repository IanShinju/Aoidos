using Aoidos.Core.Models;
using NAudio.Wave;

namespace Aoidos.Audio.Output;

/// <summary>Plays sound and lists the devices it can come out of, on each system.</summary>
public static class AudioOutput
{
    private const int LatencyMs = 140;

    public static IReadOnlyList<AudioOutputDevice> List() =>
        OperatingSystem.IsWindows() ? WindowsDevices.List()
        : OperatingSystem.IsLinux() ? PulseDevices.List()
        : [];

    /// <param name="deviceId">Null, or a device that is no longer connected, means the system's default.</param>
    public static IWavePlayer Create(string? deviceId)
    {
        if (OperatingSystem.IsWindows())
            return new WaveOutEvent { DeviceNumber = WindowsDevices.FindNumber(deviceId), DesiredLatency = LatencyMs };
        if (OperatingSystem.IsLinux())
            return new PulsePlayer(deviceId, LatencyMs);
        throw new PlatformNotSupportedException("O som ainda não funciona neste sistema.");
    }
}

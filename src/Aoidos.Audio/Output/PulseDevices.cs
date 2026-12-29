using System.Diagnostics;
using System.Runtime.InteropServices;
using Aoidos.Core.Models;

namespace Aoidos.Audio.Output;

/// <summary>Lists the outputs ("sinks") PulseAudio or PipeWire knows about, Bluetooth and HDMI included.</summary>
internal static class PulseDevices
{
    private const int ContextReady = 4;
    private const int OperationRunning = 0;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<AudioOutputDevice> List()
    {
        try
        {
            return Query();
        }
        catch (DllNotFoundException)
        {
            return [];
        }
    }

    private static List<AudioOutputDevice> Query()
    {
        var sinks = new List<(string Id, string Name)>();
        string? defaultSink = null;
        SinkCallback onSink = (_, sink, _, _) =>
        {
            if (sink == IntPtr.Zero) // end of the list
                return;
            var info = Marshal.PtrToStructure<SinkInfo>(sink);
            var id = Marshal.PtrToStringUTF8(info.Name) ?? string.Empty;
            sinks.Add((id, Marshal.PtrToStringUTF8(info.Description) ?? id));
        };
        ServerCallback onServer = (_, server, _) =>
        {
            if (server != IntPtr.Zero)
                defaultSink = Marshal.PtrToStringUTF8(Marshal.PtrToStructure<ServerInfo>(server).DefaultSinkName);
        };

        var loop = pa_mainloop_new();
        var context = pa_context_new(pa_mainloop_get_api(loop), "Aoidos");
        try
        {
            if (pa_context_connect(context, null, 0, IntPtr.Zero) < 0 ||
                !RunUntil(loop, () => pa_context_get_state(context) >= ContextReady) ||
                pa_context_get_state(context) != ContextReady)
                return [];

            Complete(loop, pa_context_get_server_info(context, onServer, IntPtr.Zero));
            Complete(loop, pa_context_get_sink_info_list(context, onSink, IntPtr.Zero));
            return sinks.ConvertAll(sink => new AudioOutputDevice(sink.Id, sink.Name, sink.Id == defaultSink));
        }
        finally
        {
            pa_context_disconnect(context);
            pa_context_unref(context);
            pa_mainloop_free(loop);
            GC.KeepAlive(onSink);
            GC.KeepAlive(onServer);
        }
    }

    private static void Complete(IntPtr loop, IntPtr operation)
    {
        if (operation == IntPtr.Zero)
            return;
        RunUntil(loop, () => pa_operation_get_state(operation) != OperationRunning);
        pa_operation_unref(operation);
    }

    private static bool RunUntil(IntPtr loop, Func<bool> isDone)
    {
        var clock = Stopwatch.StartNew();
        while (!isDone())
        {
            if (clock.Elapsed > Timeout || pa_mainloop_iterate(loop, 0, out _) < 0)
                return false;
            Thread.Sleep(2);
        }
        return true;
    }

    // Only the beginning of the library's own structures, up to the last field used here
    [StructLayout(LayoutKind.Sequential)]
    private struct SinkInfo
    {
        public IntPtr Name;
        public uint Index;
        public IntPtr Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServerInfo
    {
        public IntPtr UserName;
        public IntPtr HostName;
        public IntPtr ServerVersion;
        public IntPtr ServerName;
        public int SampleFormat;
        public uint SampleRate;
        public byte Channels;
        public IntPtr DefaultSinkName;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SinkCallback(IntPtr context, IntPtr sink, int endOfList, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ServerCallback(IntPtr context, IntPtr server, IntPtr userData);

    private const string Pulse = "libpulse.so.0";

    [DllImport(Pulse)] private static extern IntPtr pa_mainloop_new();
    [DllImport(Pulse)] private static extern void pa_mainloop_free(IntPtr loop);
    [DllImport(Pulse)] private static extern IntPtr pa_mainloop_get_api(IntPtr loop);
    [DllImport(Pulse)] private static extern int pa_mainloop_iterate(IntPtr loop, int block, out int result);
    [DllImport(Pulse)] private static extern IntPtr pa_context_new(IntPtr api, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Pulse)] private static extern int pa_context_connect(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string? server, int flags, IntPtr spawnApi);
    [DllImport(Pulse)] private static extern int pa_context_get_state(IntPtr context);
    [DllImport(Pulse)] private static extern void pa_context_disconnect(IntPtr context);
    [DllImport(Pulse)] private static extern void pa_context_unref(IntPtr context);
    [DllImport(Pulse)] private static extern IntPtr pa_context_get_server_info(IntPtr context, ServerCallback callback, IntPtr userData);
    [DllImport(Pulse)] private static extern IntPtr pa_context_get_sink_info_list(IntPtr context, SinkCallback callback, IntPtr userData);
    [DllImport(Pulse)] private static extern int pa_operation_get_state(IntPtr operation);
    [DllImport(Pulse)] private static extern void pa_operation_unref(IntPtr operation);
}

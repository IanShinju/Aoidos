using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Aoidos.Audio.Output;

/// <summary>Plays through PulseAudio, or through PipeWire, which answers to the same library on newer systems.</summary>
internal sealed class PulsePlayer(string? sinkName, int latencyMs) : IWavePlayer
{
    private const int PlaybackDirection = 1;
    private const int Float32LittleEndian = 5;
    private const uint ServerDecides = uint.MaxValue;

    private readonly ManualResetEventSlim _canContinue = new(false);
    private IWaveProvider? _source;
    private Thread? _thread;
    private volatile bool _isStopping;
    private volatile float _volume = 1;

    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    public PlaybackState PlaybackState { get; private set; } = PlaybackState.Stopped;
    public WaveFormat OutputWaveFormat => _source?.WaveFormat ?? WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public float Volume
    {
        get => _volume;
        set => _volume = value;
    }

    public void Init(IWaveProvider waveProvider)
    {
        _source = waveProvider;
        var stream = Open(waveProvider.WaveFormat);
        _thread = new Thread(() => Run(stream, waveProvider)) { IsBackground = true, Name = "Aoidos audio" };
        _thread.Start();
    }

    public void Play()
    {
        PlaybackState = PlaybackState.Playing;
        _canContinue.Set();
    }

    public void Pause()
    {
        PlaybackState = PlaybackState.Paused;
        _canContinue.Reset();
    }

    public void Stop()
    {
        _isStopping = true;
        _canContinue.Set();
    }

    /// <summary>Waits for the thread, so whoever owns the source can close it safely afterwards.</summary>
    public void Dispose()
    {
        Stop();
        _thread?.Join(TimeSpan.FromSeconds(1));
    }

    private IntPtr Open(WaveFormat format)
    {
        var sample = new SampleSpec { Format = Float32LittleEndian, Rate = (uint)format.SampleRate, Channels = (byte)format.Channels };
        var buffering = new BufferAttributes
        {
            MaxLength = ServerDecides,
            TargetLength = (uint)format.ConvertLatencyToByteSize(latencyMs),
            PreBuffer = ServerDecides,
            MinRequest = ServerDecides,
            FragmentSize = ServerDecides
        };

        try
        {
            var stream = pa_simple_new(null, "Aoidos", PlaybackDirection, sinkName, "Música", ref sample, IntPtr.Zero, ref buffering, out var error);
            if (stream == IntPtr.Zero && sinkName is not null) // the chosen device is gone
                stream = pa_simple_new(null, "Aoidos", PlaybackDirection, null, "Música", ref sample, IntPtr.Zero, ref buffering, out error);
            return stream != IntPtr.Zero ? stream : throw Failure("Não foi possível abrir a saída de áudio", error);
        }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException("Falta a biblioteca de som. Instale o pacote libpulse0 (ou pulseaudio-libs).");
        }
    }

    private void Run(IntPtr stream, IWaveProvider source)
    {
        Exception? failure = null;
        try
        {
            var buffer = new byte[source.WaveFormat.ConvertLatencyToByteSize(latencyMs / 4)];
            while (true)
            {
                _canContinue.Wait();
                if (_isStopping)
                {
                    pa_simple_flush(stream, out _);
                    break;
                }

                var count = source.Read(buffer, 0, buffer.Length);
                if (count == 0)
                {
                    pa_simple_drain(stream, out _); // lets the last moments of the song be heard
                    break;
                }

                foreach (ref var sample in MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, count)))
                    sample *= _volume;
                if (pa_simple_write(stream, buffer, (nuint)count, out var error) < 0)
                    throw Failure("A saída de áudio parou", error);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            pa_simple_free(stream);
        }

        PlaybackState = PlaybackState.Stopped;
        // Away from this thread, because the listener may dispose this player, which waits for the thread to end
        ThreadPool.QueueUserWorkItem(_ => PlaybackStopped?.Invoke(this, new StoppedEventArgs(failure)));
    }

    private static InvalidOperationException Failure(string message, int error) =>
        new($"{message}: {Marshal.PtrToStringUTF8(pa_strerror(error))}");

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes
    {
        public uint MaxLength;
        public uint TargetLength;
        public uint PreBuffer;
        public uint MinRequest;
        public uint FragmentSize;
    }

    private const string Simple = "libpulse-simple.so.0";

    [DllImport(Simple)]
    private static extern IntPtr pa_simple_new(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? server,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int direction,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? device,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string streamName,
        ref SampleSpec sample,
        IntPtr channelMap,
        ref BufferAttributes buffering,
        out int error);

    [DllImport(Simple)]
    private static extern int pa_simple_write(IntPtr stream, byte[] data, nuint bytes, out int error);

    [DllImport(Simple)]
    private static extern int pa_simple_drain(IntPtr stream, out int error);

    [DllImport(Simple)]
    private static extern int pa_simple_flush(IntPtr stream, out int error);

    [DllImport(Simple)]
    private static extern void pa_simple_free(IntPtr stream);

    [DllImport("libpulse.so.0")]
    private static extern IntPtr pa_strerror(int error);
}

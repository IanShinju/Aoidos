using NAudio.CoreAudioApi.Interfaces;
using NAudio.MediaFoundation;
using NAudio.Wave;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aoidos.Audio.Dsp;

/// <summary>
/// Reads a file with Media Foundation and lands exactly where a seek asked for. Media Foundation itself only goes to
/// the start of a block, which can be 10 seconds early in YouTube files, so the audio before the target is dropped.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAudioReader : MediaFoundationReader
{
    private const long TicksPerSecond = 10_000_000;
    private static readonly MediaFoundationReaderSettings FloatOutput = new() { RequestFloatOutput = true };

    private readonly object _positionLock = new();
    private IMFSourceReader? _source;
    private WaveFormat _waveFormat;
    private byte[] _decoded = [];
    private int _decodedOffset;
    private int _decodedCount;
    private long _dropBefore;
    private long _position;
    private long? _seekTarget;

    public WindowsAudioReader(string filePath) : base(filePath, FloatOutput)
    {
        _waveFormat = base.WaveFormat;
    }

    public override WaveFormat WaveFormat => _waveFormat ?? base.WaveFormat;

    /// <summary>Set from any thread. The seek itself happens in the next <see cref="Read"/>.</summary>
    public override long Position
    {
        get
        {
            lock (_positionLock)
                return _position;
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lock (_positionLock)
            {
                _position = value - value % BlockAlign;
                _seekTarget = _position;
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        _source ??= CreateReader(FloatOutput);

        long? target;
        lock (_positionLock)
        {
            target = _seekTarget;
            _seekTarget = null;
        }
        if (target is not null)
            SeekSource(_source, target.Value);

        var written = 0;
        while (written < count && (_decodedCount > 0 || DecodeNext(_source)))
        {
            var size = Math.Min(count - written, _decodedCount);
            Buffer.BlockCopy(_decoded, _decodedOffset, buffer, offset + written, size);
            _decodedOffset += size;
            _decodedCount -= size;
            written += size;
        }

        lock (_positionLock)
        {
            // A seek that arrived meanwhile already says where the position is
            if (_seekTarget is null)
                _position += written;
        }
        return written;
    }

    private void SeekSource(IMFSourceReader source, long target)
    {
        var time = PropVariant.FromLong(target / BlockAlign * TicksPerSecond / WaveFormat.SampleRate);
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf(time));
        try
        {
            Marshal.StructureToPtr(time, pointer, false);
            source.SetCurrentPosition(Guid.Empty, pointer);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
        _decodedCount = 0;
        _dropBefore = target;
    }

    /// <summary>Returns false at the end of the file.</summary>
    private bool DecodeNext(IMFSourceReader source)
    {
        while (true)
        {
            source.ReadSample(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out _, out var flags, out var time, out var sample);
            if (flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ERROR))
                throw new InvalidDataException("O Windows não conseguiu decodificar o áudio.");
            if (flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED))
                _waveFormat = ReadWaveFormat(source);

            if (sample is not null)
            {
                CopySample(sample);
                Marshal.ReleaseComObject(sample);

                var start = (long)Math.Round((long)time * (double)WaveFormat.SampleRate / TicksPerSecond) * BlockAlign;
                var extra = (int)Math.Clamp(_dropBefore - start, 0, _decodedCount);
                _decodedOffset = extra;
                _decodedCount -= extra;
                if (_decodedCount > 0)
                {
                    _dropBefore = 0;
                    return true;
                }
            }

            if (flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM))
                return false;
        }
    }

    private void CopySample(IMFSample sample)
    {
        sample.ConvertToContiguousBuffer(out var data);
        data.Lock(out var pointer, out _, out _decodedCount);
        if (_decoded.Length < _decodedCount)
            _decoded = new byte[_decodedCount];
        Marshal.Copy(pointer, _decoded, 0, _decodedCount);
        data.Unlock();
        Marshal.ReleaseComObject(data);
    }

    private static WaveFormat ReadWaveFormat(IMFSourceReader source)
    {
        source.GetCurrentMediaType(MediaFoundationInterop.MF_SOURCE_READER_FIRST_AUDIO_STREAM, out var current);
        var type = new MediaType(current);
        return WaveFormat.CreateIeeeFloatWaveFormat(type.SampleRate, type.ChannelCount);
    }

    protected override void Dispose(bool disposing)
    {
        if (_source is not null)
        {
            Marshal.ReleaseComObject(_source);
            _source = null;
        }
        base.Dispose(disposing);
    }
}

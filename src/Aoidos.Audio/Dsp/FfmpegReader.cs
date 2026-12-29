using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using NAudio.Wave;

namespace Aoidos.Audio.Dsp;

/// <summary>
/// Reads an audio file through ffmpeg, as floating point stereo. ffmpeg runs on its own and waits whenever
/// nobody is reading, so a paused song costs nothing. Jumping to another position starts it again from there.
/// </summary>
public sealed partial class FfmpegReader : WaveStream
{
    private readonly string _ffmpegPath;
    private readonly string _filePath;
    private Process? _decoder;
    private long _position;
    private long _seekTo = -1;

    public FfmpegReader(string filePath, string ffmpegPath)
    {
        _filePath = filePath;
        _ffmpegPath = ffmpegPath;

        // Without an output file ffmpeg only describes the input
        using var probe = Start("-hide_banner", "-nostdin", "-i", filePath);
        var description = probe.StandardError.ReadToEnd();
        probe.WaitForExit();

        var audio = AudioStreamRegex().Match(description);
        if (!audio.Success)
            throw new InvalidDataException("arquivo sem áudio legível");

        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(int.Parse(audio.Groups[1].Value, CultureInfo.InvariantCulture), 2);
        var duration = DurationRegex().Match(description);
        if (duration.Success)
            Length = ToBytes(TimeSpan.Parse(duration.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    public override WaveFormat WaveFormat { get; }
    public override long Length { get; }

    /// <summary>Can be set from any thread: the jump happens on the next read.</summary>
    public override long Position
    {
        get => Interlocked.Read(ref _seekTo) is >= 0 and var target ? target : Interlocked.Read(ref _position);
        set => Interlocked.Exchange(ref _seekTo, value - value % WaveFormat.BlockAlign);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var seekTo = Interlocked.Read(ref _seekTo);
        if (seekTo >= 0)
        {
            StopDecoder();
            Interlocked.Exchange(ref _position, seekTo);
            Interlocked.CompareExchange(ref _seekTo, -1, seekTo);
        }

        var pcm = (_decoder ??= StartDecoder()).StandardOutput.BaseStream;
        var read = pcm.ReadAtLeast(buffer.AsSpan(offset, count), count, throwOnEndOfStream: false);
        read -= read % WaveFormat.BlockAlign;
        Interlocked.Add(ref _position, read);
        return read;
    }

    private Process StartDecoder()
    {
        var start = (double)_position / WaveFormat.AverageBytesPerSecond;
        return Start(
            "-v", "quiet", "-nostdin",
            "-ss", start.ToString("0.######", CultureInfo.InvariantCulture),
            "-i", _filePath,
            "-map", "0:a:0", "-f", "f32le", "-ac", "2", "-ar", WaveFormat.SampleRate.ToString(CultureInfo.InvariantCulture),
            "pipe:1");
    }

    private Process Start(params string[] args)
    {
        var info = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException("Não foi possível iniciar o ffmpeg.");
    }

    private void StopDecoder()
    {
        if (_decoder is null)
            return;

        try { _decoder.Kill(); } catch (InvalidOperationException) { }
        _decoder.Dispose();
        _decoder = null;
    }

    private long ToBytes(TimeSpan time)
    {
        var bytes = (long)(time.TotalSeconds * WaveFormat.AverageBytesPerSecond);
        return bytes - bytes % WaveFormat.BlockAlign;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            StopDecoder();
        base.Dispose(disposing);
    }

    [GeneratedRegex(@"Stream #.*Audio:.*?(\d+) Hz")]
    private static partial Regex AudioStreamRegex();

    [GeneratedRegex(@"Duration: (\d+:\d+:\d+\.\d+)")]
    private static partial Regex DurationRegex();
}

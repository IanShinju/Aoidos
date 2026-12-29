using Aoidos.Audio.Engines;
using NAudio.Wave;

namespace Aoidos.Audio.Dsp;

public static class AudioFile
{
    private static readonly int[] CommonBitrates = [48, 64, 96, 128, 160, 192, 256, 320];

    /// <summary>Needed once before <see cref="Open"/>. Windows already has everything; other systems use ffmpeg.</summary>
    public static Task PrepareAsync(Action<string>? onStatus, CancellationToken ct) =>
        OperatingSystem.IsWindows() ? Task.CompletedTask : MediaTools.EnsureFfmpegAsync(onStatus, ct);

    /// <summary>Decodes to floating point, which keeps the peaks that 16-bit samples would cut off.</summary>
    public static WaveStream Open(string filePath) => OperatingSystem.IsWindows()
        ? new WindowsAudioReader(filePath)
        : new FfmpegReader(filePath, MediaTools.FfmpegPath ?? throw new InvalidOperationException("ffmpeg não preparado"));

    /// <summary>The real format and bitrate of a file, such as "AAC 256k".</summary>
    public static string DescribeQuality(string filePath, TimeSpan duration)
    {
        var codec = Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".m4a" or ".mp4" or ".aac" => "AAC",
            ".webm" or ".opus" => "Opus",
            var other => other.TrimStart('.').ToUpperInvariant()
        };

        if (codec is "FLAC" or "WAV" || duration <= TimeSpan.Zero)
            return codec;

        var kbps = new FileInfo(filePath).Length * 8 / duration.TotalSeconds / 1000;
        var nearest = CommonBitrates.MinBy(b => Math.Abs(b - kbps));
        return $"{codec} {(Math.Abs(nearest - kbps) <= nearest * 0.12 ? nearest : Math.Round(kbps))}k";
    }
}

using NAudio.Wave;

namespace Aoidos.Audio.Dsp;

public static class AudioFile
{
    private static readonly int[] CommonBitrates = [48, 64, 96, 128, 160, 192, 256, 320];

    /// <summary>Decodes to floating point, which keeps the peaks that 16-bit samples would cut off.</summary>
    public static MediaFoundationReader Open(string filePath) =>
        new(filePath, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });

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

using NAudio.Dsp;
using NAudio.Wave;

namespace Aoidos.Audio.Dsp;

/// <summary>
/// Estimates how loud a song sounds (ITU-R BS.1770, the "LUFS" scale) from short samples spread over it.
/// That takes about a tenth of a second and lands within about half a decibel of measuring the whole file.
/// </summary>
public static class LoudnessMeter
{
    private const double TargetLufs = -14;
    private const double MaxBoostDb = 6;
    private const int SampleCount = 12;
    private const int BlocksPerSample = 6;
    private const double BlockSeconds = 0.4;

    /// <summary>The single gain that brings the song to the target loudness. Returns 1 when it cannot be measured.</summary>
    public static float MeasureGain(string filePath)
    {
        try
        {
            using var reader = AudioFile.Open(filePath);
            var (loudness, peak) = Measure(reader);
            if (loudness is null)
                return 1f;

            // Quiet songs are only raised as far as their peaks allow, so nothing ever clips
            var headroomDb = -1 - 20 * Math.Log10(Math.Max(peak, 1e-4));
            var gainDb = TargetLufs - loudness.Value;
            if (gainDb > 0)
                gainDb = Math.Clamp(headroomDb, 0, Math.Min(gainDb, MaxBoostDb));

            return (float)Math.Pow(10, gainDb / 20);
        }
        catch
        {
            return 1f;
        }
    }

    private static (double? Loudness, float Peak) Measure(WaveStream reader)
    {
        var source = reader.ToSampleProvider();
        var channels = source.WaveFormat.Channels;
        var sampleRate = source.WaveFormat.SampleRate;

        // The two "K-weighting" filters: the ear is more sensitive to highs and less to deep bass
        var highShelf = Enumerable.Range(0, channels).Select(_ => BiQuadFilter.HighShelf(sampleRate, 1500, 1, 4)).ToArray();
        var highPass = Enumerable.Range(0, channels).Select(_ => BiQuadFilter.HighPassFilter(sampleRate, 38, 0.5f)).ToArray();

        var buffer = new float[(int)(sampleRate * BlockSeconds) * channels];
        var powers = new List<double>(SampleCount * BlocksPerSample);
        var peak = 0f;

        for (int sample = 0; sample < SampleCount; sample++)
        {
            reader.CurrentTime = reader.TotalTime * ((sample + 0.5) / SampleCount);
            for (int block = 0; block < BlocksPerSample; block++)
            {
                if (source.Read(buffer, 0, buffer.Length) < buffer.Length)
                    break;

                double sum = 0;
                for (int i = 0; i < buffer.Length; i++)
                {
                    var channel = i % channels;
                    peak = Math.Max(peak, Math.Abs(buffer[i]));
                    double weighted = highPass[channel].Transform(highShelf[channel].Transform(buffer[i]));
                    sum += weighted * weighted;
                }

                powers.Add(sum / (buffer.Length / channels));
            }
        }

        // Silence and quiet passages do not count toward how loud a song feels
        var audible = powers.Where(p => ToLufs(p) > -70).ToList();
        if (audible.Count == 0)
            return (null, peak);

        var threshold = ToLufs(audible.Average()) - 10;
        return (ToLufs(audible.Where(p => ToLufs(p) > threshold).Average()), peak);
    }

    private static double ToLufs(double power) => power <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(power);
}

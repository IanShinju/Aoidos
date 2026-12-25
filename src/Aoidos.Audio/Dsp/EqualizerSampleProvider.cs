using Aoidos.Core.Models;
using NAudio.Dsp;
using NAudio.Wave;

namespace Aoidos.Audio.Dsp;

/// <summary>
/// Ultra-lightweight 5-band peaking EQ + smooth real-time loudness normalization & soft clipper.
/// Runs inline on the audio sample stream with zero heap allocations per buffer.
/// </summary>
public sealed class EqualizerSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly int _sampleRate;
    private readonly BiQuadFilter[,] _filters; // [channel, band]
    private readonly object _filterLock = new();

    private bool _eqEnabled;
    private bool _normalizeEnabled;
    private float _currentGain = 1.0f;

    public EqualizerSampleProvider(ISampleProvider source, EqualizerSettings initialSettings)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        _sampleRate = source.WaveFormat.SampleRate;
        _filters = new BiQuadFilter[_channels, EqualizerSettings.Frequencies.Length];

        UpdateSettings(initialSettings);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public void UpdateSettings(EqualizerSettings settings)
    {
        lock (_filterLock)
        {
            _eqEnabled = settings.IsEnabled;
            _normalizeEnabled = settings.NormalizeVolume;

            var gains = settings.BandGainsDb is { Length: 5 }
                ? settings.BandGainsDb
                : [0f, 0f, 0f, 0f, 0f];

            for (int ch = 0; ch < _channels; ch++)
            {
                for (int b = 0; b < EqualizerSettings.Frequencies.Length; b++)
                {
                    var freq = Math.Min(EqualizerSettings.Frequencies[b], (_sampleRate * 0.45f));
                    _filters[ch, b] = BiQuadFilter.PeakingEQ(_sampleRate, freq, 1.0f, gains[b]);
                }
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read <= 0)
            return read;

        bool eqOn;
        bool normOn;
        lock (_filterLock)
        {
            eqOn = _eqEnabled;
            normOn = _normalizeEnabled;

            if (eqOn)
            {
                for (int i = 0; i < read; i++)
                {
                    int ch = i % _channels;
                    float sample = buffer[offset + i];
                    for (int b = 0; b < EqualizerSettings.Frequencies.Length; b++)
                        sample = _filters[ch, b].Transform(sample);
                    buffer[offset + i] = sample;
                }
            }
        }

        if (normOn)
        {
            // Compute block RMS and smoothly steer toward target loudness (-14 LUFS approx ~0.18 RMS)
            double sumSq = 0;
            for (int i = 0; i < read; i++)
            {
                float s = buffer[offset + i];
                sumSq += s * s;
            }

            float rms = (float)Math.Sqrt(sumSq / read);
            const float targetRms = 0.18f;
            float desiredGain = rms > 0.008f
                ? Math.Clamp(targetRms / rms, 0.45f, 2.0f)
                : _currentGain;

            // Smooth attack/release so volume never pumps abruptly
            float alpha = desiredGain < _currentGain ? 0.12f : 0.025f;
            _currentGain += (desiredGain - _currentGain) * alpha;

            for (int i = 0; i < read; i++)
            {
                float s = buffer[offset + i] * _currentGain;
                // Gentle tanh soft-limiter to prevent digital clipping
                buffer[offset + i] = MathF.Tanh(s * 0.95f);
            }
        }
        else if (eqOn)
        {
            // Soft guard against EQ boost clipping
            for (int i = 0; i < read; i++)
            {
                float s = buffer[offset + i];
                if (s > 0.98f || s < -0.98f)
                    buffer[offset + i] = MathF.Tanh(s);
            }
        }

        return read;
    }
}

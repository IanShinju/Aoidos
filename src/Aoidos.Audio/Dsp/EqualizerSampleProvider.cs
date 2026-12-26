using Aoidos.Core.Models;
using NAudio.Dsp;
using NAudio.Wave;

namespace Aoidos.Audio.Dsp;

/// <summary>
/// Ultra-lightweight 5-band peaking EQ + one fixed loudness gain per song & soft limiter.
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
    private readonly float _normalizationGain;
    private float _currentGain;

    /// <param name="normalizationGain">The same for the whole song, so its quiet and loud parts keep their contrast.</param>
    public EqualizerSampleProvider(ISampleProvider source, EqualizerSettings initialSettings, float normalizationGain)
    {
        _normalizationGain = normalizationGain;
        _source = source;
        _channels = source.WaveFormat.Channels;
        _sampleRate = source.WaveFormat.SampleRate;
        _filters = new BiQuadFilter[_channels, EqualizerSettings.Frequencies.Length];

        UpdateSettings(initialSettings);
        _currentGain = TargetGain;
    }

    private float TargetGain => _normalizeEnabled ? _normalizationGain : 1f;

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
        float targetGain;
        lock (_filterLock)
        {
            eqOn = _eqEnabled;
            targetGain = TargetGain;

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

        if (_currentGain != 1f || targetGain != 1f)
        {
            // Turning normalization on or off glides over one buffer instead of clicking
            var step = (targetGain - _currentGain) / read;
            for (int i = 0; i < read; i++)
                buffer[offset + i] *= _currentGain + step * i;
            _currentGain = targetGain;
        }

        if (eqOn)
        {
            for (int i = 0; i < read; i++)
                buffer[offset + i] = Limit(buffer[offset + i]);
        }

        return read;
    }

    /// <summary>Leaves normal samples untouched and bends the ones an EQ boost pushed too far, instead of cutting them.</summary>
    private static float Limit(float sample)
    {
        const float knee = 0.9f;
        var level = Math.Abs(sample);
        return level <= knee
            ? sample
            : MathF.CopySign(knee + (1 - knee) * MathF.Tanh((level - knee) / (1 - knee)), sample);
    }
}

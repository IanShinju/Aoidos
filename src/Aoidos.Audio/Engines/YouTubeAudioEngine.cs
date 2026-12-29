using System.Collections.Concurrent;
using Aoidos.Audio.Dsp;
using Aoidos.Audio.Output;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using NAudio.Wave;

namespace Aoidos.Audio.Engines;

/// <summary>
/// Thread-safe audio engine with persistent local disk caching and automatic background preloading.
/// Cached tracks start in 0ms with zero network or yt-dlp overhead.
/// Verifies real PCM sample readability before playing (guards against broken/DASH containers).
/// </summary>
public sealed class YouTubeAudioEngine : IAudioEngine
{
    private readonly YtDlpStreamResolver _resolver = new();
    private readonly HttpClient _directHttp = new(new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxConnectionsPerServer = 2
    })
    { Timeout = TimeSpan.FromSeconds(30) };
    private readonly MockAudioEngine _mockFallback = new();
    private readonly Func<Track, bool, CancellationToken, Task<PlaybackFallbackResult>>? _fallbackResolver;
    private readonly ConcurrentQueue<Track> _preloadQueue = new();
    private readonly SemaphoreSlim _preloadSignal = new(0);
    private readonly CancellationTokenSource _preloadCts = new();
    private readonly object _sync = new();

    private CancellationTokenSource? _loadCts;
    private WaveStream? _reader;
    private EqualizerSampleProvider? _eqProvider;
    private EqualizerSettings _eqSettings = new();
    private IWavePlayer? _output;
    private string? _outputDeviceId;
    private System.Timers.Timer? _positionTimer;
    private readonly ConcurrentDictionary<string, float> _gains = new();
    private bool _usingMock;
    private bool _manualStop;
    private bool _isPlaying;
    private bool _isLoading;
    private bool _isMuted;
    private double _volume = 0.78;
    private bool _disposed;

    public YouTubeAudioEngine(
        Func<Track, bool, CancellationToken, Task<PlaybackFallbackResult>>? fallbackResolver = null)
    {
        _fallbackResolver = fallbackResolver;
        _mockFallback.TrackChanged += t => { if (_usingMock) TrackChanged?.Invoke(t); };
        _mockFallback.PlaybackStateChanged += p => { if (_usingMock) { _isPlaying = p; PlaybackStateChanged?.Invoke(p); } };
        _mockFallback.PositionChanged += pos => { if (_usingMock) PositionChanged?.Invoke(pos); };
        _mockFallback.TrackEnded += () => { if (_usingMock) TrackEnded?.Invoke(); };

        // Start low-priority sequential background preloader
        _ = Task.Run(PreloadWorkerLoopAsync);
    }

    public Track? CurrentTrack { get; private set; }
    public bool IsPlaying => _usingMock ? _mockFallback.IsPlaying : _isPlaying;
    public double Volume => _volume;
    public bool IsMuted => _isMuted;
    public PlaybackSource? Source { get; private set; }
    public bool FailedToLoad { get; private set; }

    public TimeSpan Duration
    {
        get
        {
            if (_usingMock)
                return _mockFallback.Duration;

            lock (_sync)
            {
                if (_reader is not null && _reader.TotalTime > TimeSpan.Zero)
                    return _reader.TotalTime;
                return CurrentTrack?.Duration ?? TimeSpan.Zero;
            }
        }
    }

    public TimeSpan Position
    {
        get
        {
            if (_usingMock)
                return _mockFallback.Position;

            lock (_sync)
            {
                if (_reader is null)
                    return TimeSpan.Zero;

                try
                {
                    var pos = _reader.CurrentTime;
                    return pos < TimeSpan.Zero ? TimeSpan.Zero : pos;
                }
                catch
                {
                    return TimeSpan.Zero;
                }
            }
        }
    }

    public event Action<Track?>? TrackChanged;
    public event Action<bool>? PlaybackStateChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action? TrackEnded;
    public event Action<string?>? StatusChanged;
    public event Action<PlaybackSource?>? SourceChanged;

    public void PreloadTracks(IEnumerable<Track> tracks)
    {
        if (_disposed)
            return;

        foreach (var track in tracks)
        {
            if (IsOfflineMockTrack(track) || !string.IsNullOrEmpty(track.LocalFilePath) || !string.IsNullOrEmpty(track.DirectStreamUrl))
                continue;

            if (FindCachedFile(track) is not null)
                continue;

            _preloadQueue.Enqueue(track);
            _preloadSignal.Release();
        }
    }

    public void ApplyEqualizer(EqualizerSettings settings)
    {
        lock (_sync)
        {
            _eqSettings = new EqualizerSettings
            {
                IsEnabled = settings.IsEnabled,
                NormalizeVolume = settings.NormalizeVolume,
                PresetName = settings.PresetName,
                BandGainsDb = [.. settings.BandGainsDb]
            };
            _eqProvider?.UpdateSettings(_eqSettings);
        }
    }

    public async Task LoadAsync(Track track, CancellationToken ct = default)
    {
        CancelAndStopCurrent();
        CurrentTrack = track;
        SetSource(null);

        if (IsOfflineMockTrack(track))
        {
            _usingMock = true;
            await _mockFallback.LoadAsync(track, ct);
            return;
        }

        _usingMock = false;
        StatusChanged?.Invoke(FindCachedFile(track) is not null ? "Local · Pronto" : null);
        TrackChanged?.Invoke(track);
        PlaybackStateChanged?.Invoke(false);
        PositionChanged?.Invoke(TimeSpan.Zero);
    }

    public async Task LoadAndPlayAsync(Track track, CancellationToken ct = default)
    {
        CancelAndStopCurrent();
        CurrentTrack = track;
        SetSource(null);

        if (IsOfflineMockTrack(track))
        {
            _usingMock = true;
            await _mockFallback.LoadAndPlayAsync(track, ct);
            return;
        }

        _usingMock = false;
        TrackChanged?.Invoke(track);
        PositionChanged?.Invoke(TimeSpan.Zero);

        var cts = new CancellationTokenSource();
        lock (_sync)
        {
            _loadCts = cts;
            _isLoading = true;
            FailedToLoad = false;
        }

        var isInstant = !string.IsNullOrEmpty(track.LocalFilePath) || FindCachedFile(track) is not null;
        StatusChanged?.Invoke(isInstant || !_resolver.CanDownload ? null : "Carregando áudio...");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, cts.Token);
        await Task.Run(() => LoadAndPlayOnWorkerAsync(track, linked.Token), linked.Token).ConfigureAwait(false);
    }

    public async Task PlayAsync(CancellationToken ct = default)
    {
        if (_usingMock)
        {
            await _mockFallback.PlayAsync(ct);
            return;
        }

        bool needsStream = false;
        bool needsOutput = false;
        lock (_sync)
        {
            if (_isLoading)
                return;

            if (_output is not null && _reader is not null)
            {
                if (_output.PlaybackState != PlaybackState.Playing)
                    StartOutputLocked(_output);
            }
            else if (_reader is not null)
            {
                needsOutput = true; // the song ended or its device was unplugged
            }
            else if (CurrentTrack is not null)
            {
                needsStream = true;
            }
        }

        if (needsStream && CurrentTrack is not null)
        {
            await LoadAndPlayAsync(CurrentTrack, ct);
            return;
        }

        if (needsOutput && !await Task.Run(() => TryReopenOutput(play: true), ct))
            return;

        PlaybackStateChanged?.Invoke(true);
    }

    public IReadOnlyList<AudioOutputDevice> GetOutputDevices() => AudioOutput.List();

    /// <summary>Moves the current song to the new device without restarting it.</summary>
    public Task SetOutputDeviceAsync(string? deviceId) => Task.Run(() =>
    {
        IWavePlayer? oldOutput;
        bool wasPlaying;
        lock (_sync)
        {
            if (_outputDeviceId == deviceId)
                return;

            _outputDeviceId = deviceId;
            oldOutput = _output;
            wasPlaying = _isPlaying;
            if (oldOutput is null || _reader is null)
                return;

            _output = null;
        }

        CloseOutput(oldOutput);
        if (!TryReopenOutput(wasPlaying) && wasPlaying)
            PlaybackStateChanged?.Invoke(false);
    });

    private bool TryReopenOutput(bool play)
    {
        lock (_sync)
        {
            if (_disposed || _output is not null || _reader is null || _eqProvider is null)
                return _output is not null;

            try
            {
                if (_reader.TotalTime > TimeSpan.Zero && _reader.CurrentTime >= _reader.TotalTime - TimeSpan.FromMilliseconds(300))
                    _reader.CurrentTime = TimeSpan.Zero;

                _output = CreateOutput(_eqProvider);
                if (play)
                    StartOutputLocked(_output);
                return true;
            }
            catch (Exception ex)
            {
                _isPlaying = false;
                StopTimerLocked();
                StatusChanged?.Invoke(ex.Message);
                return false;
            }
        }
    }

    private IWavePlayer CreateOutput(ISampleProvider source)
    {
        var output = AudioOutput.Create(_outputDeviceId);
        try
        {
            output.Init(source);
            output.Volume = _isMuted ? 0f : (float)_volume;
            output.PlaybackStopped += OnPlaybackStopped;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private void StartOutputLocked(IWavePlayer output)
    {
        _manualStop = false;
        output.Play();
        _isPlaying = true;
        StartTimerLocked();
    }

    /// <summary>Returns once the output no longer reads the song, so the same song can go on in another output.</summary>
    private void CloseOutput(IWavePlayer output)
    {
        output.PlaybackStopped -= OnPlaybackStopped;
        using var stopped = new ManualResetEventSlim();
        EventHandler<StoppedEventArgs> onStopped = (_, _) => stopped.Set();
        output.PlaybackStopped += onStopped;
        try
        {
            var wasRunning = output.PlaybackState != PlaybackState.Stopped;
            output.Stop();
            if (wasRunning)
                stopped.Wait(TimeSpan.FromMilliseconds(600));
        }
        catch { }

        output.PlaybackStopped -= onStopped;
        output.Dispose();
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        if (_usingMock)
        {
            await _mockFallback.PauseAsync(ct);
            return;
        }

        TimeSpan currentPos;
        lock (_sync)
        {
            _manualStop = true;
            if (_output is not null && _output.PlaybackState == PlaybackState.Playing)
                _output.Pause();

            _isPlaying = false;
            StopTimerLocked();
            currentPos = _reader?.CurrentTime ?? TimeSpan.Zero;
        }

        PositionChanged?.Invoke(currentPos);
        PlaybackStateChanged?.Invoke(false);
    }

    public Task TogglePlayPauseAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_isLoading)
                return Task.CompletedTask;
        }

        return IsPlaying ? PauseAsync(ct) : PlayAsync(ct);
    }

    public async Task SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        if (_usingMock)
        {
            await _mockFallback.SeekAsync(position, ct);
            return;
        }

        TimeSpan clamped = position;
        lock (_sync)
        {
            if (_reader is null)
                return;

            var max = _reader.TotalTime > TimeSpan.Zero ? _reader.TotalTime : (CurrentTrack?.Duration ?? TimeSpan.Zero);
            clamped = position < TimeSpan.Zero ? TimeSpan.Zero : (max > TimeSpan.Zero && position > max ? max : position);

            try
            {
                _reader.CurrentTime = clamped;
            }
            catch { }
        }

        PositionChanged?.Invoke(clamped);
    }

    public void SetVolume(double volume)
    {
        _volume = Math.Clamp(volume, 0.0, 1.0);
        if (_volume > 0 && _isMuted)
            _isMuted = false;

        _mockFallback.SetVolume(_volume);
        ApplyVolumeLocked();
    }

    public void SetMuted(bool muted)
    {
        _isMuted = muted;
        _mockFallback.SetMuted(muted);
        ApplyVolumeLocked();
    }

    private async Task LoadAndPlayOnWorkerAsync(Track track, CancellationToken ct)
    {
        // Without an account nothing comes from YouTube, and the app does not talk about it
        Action<string>? onStatus = _resolver.CanDownload ? msg => StatusChanged?.Invoke(msg) : null;
        try
        {
            var (localFile, versionTitle) = await ResolveAudioFileWithRedundancyAsync(track, onStatus, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                return;

            await AudioFile.PrepareAsync(msg => StatusChanged?.Invoke(msg), ct).ConfigureAwait(false);
            var reader = OpenAndVerifyReaderWithHeal(localFile, out var failureDetail);
            if (reader is null && string.IsNullOrEmpty(track.LocalFilePath))
            {
                _resolver.InvalidateCache(track.Id);
                _resolver.InvalidateFile(localFile);
                (localFile, versionTitle) = await ResolveAudioFileWithRedundancyAsync(track, onStatus, ct).ConfigureAwait(false);
                reader = OpenAndVerifyReaderWithHeal(localFile, out failureDetail);
            }

            if (reader is null && string.IsNullOrEmpty(track.LocalFilePath))
            {
                // Never leave an unplayable file poisoned in cache
                _resolver.InvalidateFile(localFile);

                // Layer 4 fallback if the primary downloaded container was unsupported (e.g. webm/opus)
                if (_fallbackResolver is not null && string.IsNullOrEmpty(track.DirectStreamUrl))
                {
                    StatusChanged?.Invoke("Tentando fonte alternativa...");
                    var alt = await _fallbackResolver(track, true, ct).ConfigureAwait(false);
                    string? altFile = null;
                    if (!string.IsNullOrEmpty(alt.LocalFilePath) && File.Exists(alt.LocalFilePath))
                        altFile = alt.LocalFilePath;
                    else if (!string.IsNullOrEmpty(alt.DirectStreamUrl))
                        altFile = await DownloadDirectStreamToCacheAsync(track, alt.DirectStreamUrl, ct).ConfigureAwait(false);

                    if (!string.IsNullOrEmpty(altFile))
                    {
                        reader = OpenAndVerifyReaderWithHeal(altFile, out failureDetail);
                        if (reader is null)
                            _resolver.InvalidateFile(altFile);
                        else
                            (localFile, versionTitle) = (altFile, alt.VersionTitle);
                    }
                }
            }

            if (reader is null)
            {
                var ext = Path.GetExtension(localFile).TrimStart('.').ToUpperInvariant();
                var detail = string.IsNullOrWhiteSpace(failureDetail)
                    ? (string.IsNullOrWhiteSpace(ext) ? string.Empty : $" ({ext})")
                    : $" ({(string.IsNullOrWhiteSpace(ext) ? string.Empty : ext + " · ")}{failureDetail})";
                throw new InvalidDataException($"Não foi possível abrir este formato de áudio{detail}.");
            }

            if (ct.IsCancellationRequested)
            {
                reader.Dispose();
                return;
            }

            var gain = GetNormalizationGain(localFile);
            EqualizerSampleProvider eqProvider;
            lock (_sync)
            {
                eqProvider = new EqualizerSampleProvider(reader.ToSampleProvider(), _eqSettings, gain);
            }

            IWavePlayer output;
            try
            {
                output = CreateOutput(eqProvider);
            }
            catch
            {
                reader.Dispose();
                throw;
            }

            lock (_sync)
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    output.PlaybackStopped -= OnPlaybackStopped;
                    output.Dispose();
                    reader.Dispose();
                    _isLoading = false;
                    return;
                }

                _reader = reader;
                _eqProvider = eqProvider;
                _output = output;
                _isLoading = false;
                StartOutputLocked(output);
            }

            StatusChanged?.Invoke(null);
            TrackChanged?.Invoke(track);
            SetSource(new PlaybackSource(SourceOf(localFile), AudioFile.DescribeQuality(localFile, reader.TotalTime), versionTitle));
            PlaybackStateChanged?.Invoke(true);
        }
        catch (OperationCanceledException)
        {
            lock (_sync) { _isLoading = false; }
        }
        catch (Exception ex)
        {
            FailedToLoad = true;
            ClearLoadingWithStatus(ex is SignInRequiredException ? null : ex.Message);
            PlaybackStateChanged?.Invoke(false);
        }
    }

    /// <param name="VersionTitle">What was found when the song had to be looked up in another service.</param>
    private sealed record ResolvedAudio(string FilePath, string? VersionTitle = null);

    /// <summary>
    /// A song from another service may have been saved from Audius (always MP3) while YouTube was failing.
    /// That was a stand-in, so it is not taken as the song's own file and YouTube gets another chance.
    /// </summary>
    private string? FindCachedFile(Track track)
    {
        var file = _resolver.TryGetCachedFile(track.Id);
        return file is not null && SourceOf(file) == AudiusId && track.SourceId != AudiusId ? null : file;
    }

    private const string AudiusId = "audius";

    private string SourceOf(string filePath) =>
        !_resolver.IsInCacheDirectory(filePath) ? "local"
        : Path.GetExtension(filePath).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? AudiusId
        : "youtube-music";

    private void SetSource(PlaybackSource? source)
    {
        Source = source;
        SourceChanged?.Invoke(source);
    }

    private float GetNormalizationGain(string filePath) => _gains.GetOrAdd(filePath, LoudnessMeter.MeasureGain);

    private async Task<ResolvedAudio> ResolveAudioFileWithRedundancyAsync(Track track, Action<string>? onStatus, CancellationToken ct)
    {
        // Layer 1: Direct local offline file (0ms, zero network)
        if (!string.IsNullOrEmpty(track.LocalFilePath) && File.Exists(track.LocalFilePath))
            return new ResolvedAudio(track.LocalFilePath);
        // Layer 2: Persistent local audio cache (0ms, zero network)
        var cached = FindCachedFile(track);
        if (cached is not null)
            return new ResolvedAudio(cached);

        // Direct HTTP stream (e.g. Audius track)
        if (!string.IsNullOrEmpty(track.DirectStreamUrl))
            return new ResolvedAudio(await DownloadDirectStreamToCacheAsync(track, track.DirectStreamUrl, ct).ConfigureAwait(false));

        var isNativeYouTube = track.SourceId == "youtube-music" && !track.Id.StartsWith("sp:", StringComparison.OrdinalIgnoreCase);

        // Layer 3: Primary streaming resolution (Local Match -> YouTube Music -> yt-dlp search)
        try
        {
            if (isNativeYouTube)
            {
                return new ResolvedAudio(await _resolver.GetOrDownloadAsync(track.Id, onStatus, ct).ConfigureAwait(false));
            }

            // Spotify / Custom imported track: check Local library match or YouTube Music match first
            if (_fallbackResolver is not null)
            {
                onStatus?.Invoke("Buscando fonte de áudio...");
                var match = await _fallbackResolver(track, false, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(match.LocalFilePath) && File.Exists(match.LocalFilePath))
                    return new ResolvedAudio(match.LocalFilePath);

                if (!string.IsNullOrEmpty(match.ResolvedYouTubeVideoId))
                {
                    var file = await _resolver.GetOrDownloadAsync(match.ResolvedYouTubeVideoId, onStatus, ct).ConfigureAwait(false);
                    return new ResolvedAudio(file, match.VersionTitle);
                }

                if (!string.IsNullOrEmpty(match.DirectStreamUrl))
                    return new ResolvedAudio(await DownloadDirectStreamToCacheAsync(track, match.DirectStreamUrl, ct).ConfigureAwait(false), match.VersionTitle);
            }

            // Direct yt-dlp search fallback
            return new ResolvedAudio(await _resolver.GetOrDownloadByQueryAsync(track, onStatus, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch when (_fallbackResolver is not null)
        {
            // Layer 4: Ultimate Redundancy — if primary source failed/blocked, try Local + Free/Open Audius!
            onStatus?.Invoke("Tentando fonte alternativa...");
            var alt = await _fallbackResolver(track, true, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(alt.LocalFilePath) && File.Exists(alt.LocalFilePath))
                return new ResolvedAudio(alt.LocalFilePath);

            if (!string.IsNullOrEmpty(alt.DirectStreamUrl))
                return new ResolvedAudio(await DownloadDirectStreamToCacheAsync(track, alt.DirectStreamUrl, ct).ConfigureAwait(false), alt.VersionTitle);

            throw;
        }
    }

    private async Task<string> DownloadDirectStreamToCacheAsync(Track track, string url, CancellationToken ct)
    {
        // A stand-in gets its own name, so it never takes the place of the real song in the cache
        var cacheKey = track.SourceId == AudiusId ? track.Id : $"standin-{track.Id}";
        if (_resolver.TryGetCachedFile(cacheKey) is { } cached)
            return cached;

        StatusChanged?.Invoke("Baixando faixa livre...");
        var safeId = YtDlpStreamResolver.SanitizeCacheKey(cacheKey);
        var dest = Path.Combine(_resolver.CacheDirectory, $"{safeId}.mp3");
        var part = dest + ".part";

        using var resp = await _directHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await using (var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var fs = File.Create(part))
        {
            await net.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        File.Move(part, dest, overwrite: true);
        return dest;
    }

    private WaveStream? OpenAndVerifyReaderWithHeal(string filePath, out string? failureDetail)
    {
        // Self-heal cached YouTube DASH M4A/MP4 files whose edts/elst box triggers the
        // Windows Media Foundation immediate-EOF bug (including files cached before this fix).
        if (_resolver.IsInCacheDirectory(filePath))
        {
            var ext = Path.GetExtension(filePath);
            if (ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                Mp4DashSanitizer.NeutralizeFragmentedEditLists(filePath);
            }
        }

        return OpenAndVerifyReader(filePath, out failureDetail);
    }

    private static WaveStream? OpenAndVerifyReader(string filePath, out string? failureDetail)
    {
        WaveStream? reader = null;
        try
        {
            reader = AudioFile.Open(filePath);
            var probe = new byte[4096];
            var read = reader.Read(probe, 0, probe.Length);
            if (read <= 0)
            {
                reader.Dispose();
                failureDetail = "0 bytes lidos";
                return null;
            }

            reader.Position = 0;
            failureDetail = null;
            return reader;
        }
        catch (Exception ex)
        {
            reader?.Dispose();
            failureDetail = ex.Message;
            return null;
        }
    }

    private async Task PreloadWorkerLoopAsync()
    {
        var ct = _preloadCts.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _preloadSignal.WaitAsync(ct).ConfigureAwait(false);

                // Don't compete with an active foreground track load
                while (_isLoading && !ct.IsCancellationRequested)
                    await Task.Delay(350, ct).ConfigureAwait(false);

                if (!_preloadQueue.TryDequeue(out var track))
                    continue;

                if (FindCachedFile(track) is not null)
                    continue;

                var (file, _) = await ResolveAudioFileWithRedundancyAsync(track, onStatus: null, ct).ConfigureAwait(false);

                // Validate cached file silently so only playable tracks stay in cache
                await AudioFile.PrepareAsync(onStatus: null, ct).ConfigureAwait(false);
                using var check = OpenAndVerifyReaderWithHeal(file, out _);
                if (check is null && string.IsNullOrEmpty(track.LocalFilePath))
                {
                    _resolver.InvalidateCache(track.Id);
                    _resolver.InvalidateFile(file);
                }
                else if (check is not null)
                {
                    GetNormalizationGain(file); // ready before the song starts
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Preloading is best-effort; never interrupt playback
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
    }

    private void ClearLoadingWithStatus(string? message)
    {
        lock (_sync)
        {
            _isLoading = false;
            _isPlaying = false;
            StopTimerLocked();
        }
        StatusChanged?.Invoke(message);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool shouldTriggerEnded;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(sender, _output))
                return;

            // A stopped output cannot go on, so the next play opens another one
            var finished = _output!;
            _output = null;
            ThreadPool.QueueUserWorkItem(_ => finished.Dispose());

            if (_manualStop)
                return;

            var wasPlaying = _isPlaying;
            _isPlaying = false;
            StopTimerLocked();

            // Natural EOF: the output stopped while playing with no manual stop/pause and no error
            shouldTriggerEnded = wasPlaying && e.Exception is null;
        }

        if (e.Exception is not null)
            StatusChanged?.Invoke($"Interrompido: {e.Exception.Message}");

        PlaybackStateChanged?.Invoke(false);

        if (shouldTriggerEnded)
            TrackEnded?.Invoke();
    }

    private void CancelAndStopCurrent()
    {
        CancellationTokenSource? ctsToCancel;
        IWavePlayer? oldOutput;
        WaveStream? oldReader;

        lock (_sync)
        {
            ctsToCancel = _loadCts;
            _loadCts = null;

            _manualStop = true;
            _isLoading = false;
            _isPlaying = false;
            StopTimerLocked();

            oldOutput = _output;
            _output = null;

            oldReader = _reader;
            _reader = null;
            _eqProvider = null;
        }

        try { ctsToCancel?.Cancel(); } catch { }
        ctsToCancel?.Dispose();

        if (oldOutput is not null)
        {
            oldOutput.PlaybackStopped -= OnPlaybackStopped;
            try { oldOutput.Stop(); } catch { }
            oldOutput.Dispose();
        }

        oldReader?.Dispose();
    }

    private void ApplyVolumeLocked()
    {
        lock (_sync)
        {
            if (_output is not null)
                _output.Volume = _isMuted ? 0f : (float)_volume;
        }
    }

    private void StartTimerLocked()
    {
        if (_positionTimer is null)
        {
            _positionTimer = new System.Timers.Timer(250) { AutoReset = true };
            _positionTimer.Elapsed += OnPositionTick;
        }
        _positionTimer.Start();
    }

    private void StopTimerLocked()
    {
        _positionTimer?.Stop();
    }

    private void OnPositionTick(object? sender, System.Timers.ElapsedEventArgs e)
    {
        if (_disposed || _usingMock)
            return;

        TimeSpan pos;
        lock (_sync)
        {
            if (!_isPlaying || _reader is null)
                return;

            try
            {
                pos = _reader.CurrentTime;
            }
            catch
            {
                return;
            }
        }

        PositionChanged?.Invoke(pos);
    }

    private static bool IsOfflineMockTrack(Track track) =>
        track.Id.StartsWith("trk-", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try { _preloadCts.Cancel(); } catch { }
        try { _preloadCts.Dispose(); } catch { }
        CancelAndStopCurrent();
        try { _positionTimer?.Dispose(); } catch { }
        try { _mockFallback.Dispose(); } catch { }
        try { _directHttp.Dispose(); } catch { }
    }
}

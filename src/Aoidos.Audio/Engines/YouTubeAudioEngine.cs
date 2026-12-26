using System.Collections.Concurrent;
using Aoidos.Audio.Dsp;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using NAudio.Wave;

namespace Aoidos.Audio.Engines;

/// <summary>
/// Thread-safe native Windows audio engine with persistent local disk caching and automatic background preloading.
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
    private MediaFoundationReader? _reader;
    private EqualizerSampleProvider? _eqProvider;
    private EqualizerSettings _eqSettings = new();
    private WaveOutEvent? _waveOut;
    private System.Timers.Timer? _positionTimer;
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

    public void PreloadTracks(IEnumerable<Track> tracks)
    {
        if (_disposed)
            return;

        foreach (var track in tracks)
        {
            if (IsOfflineMockTrack(track) || !string.IsNullOrEmpty(track.LocalFilePath) || !string.IsNullOrEmpty(track.DirectStreamUrl))
                continue;

            if (_resolver.TryGetCachedFile(track.Id) is not null)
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

        if (IsOfflineMockTrack(track))
        {
            _usingMock = true;
            await _mockFallback.LoadAsync(track, ct);
            return;
        }

        _usingMock = false;
        StatusChanged?.Invoke(_resolver.TryGetCachedFile(track.Id) is not null ? "Local · Pronto" : null);
        TrackChanged?.Invoke(track);
        PlaybackStateChanged?.Invoke(false);
        PositionChanged?.Invoke(TimeSpan.Zero);
    }

    public async Task LoadAndPlayAsync(Track track, CancellationToken ct = default)
    {
        CancelAndStopCurrent();
        CurrentTrack = track;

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
        }

        var isInstant = !string.IsNullOrEmpty(track.LocalFilePath) || _resolver.TryGetCachedFile(track.Id) is not null;
        if (!isInstant)
            StatusChanged?.Invoke("Carregando áudio...");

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
        lock (_sync)
        {
            if (_isLoading)
                return;

            if (_waveOut is not null && _reader is not null)
            {
                if (_waveOut.PlaybackState != PlaybackState.Playing)
                {
                    _manualStop = false;
                    _waveOut.Play();
                    _isPlaying = true;
                    StartTimerLocked();
                }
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

        PlaybackStateChanged?.Invoke(true);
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
            if (_waveOut is not null && _waveOut.PlaybackState == PlaybackState.Playing)
                _waveOut.Pause();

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
        try
        {
            var localFile = await ResolveAudioFileWithRedundancyAsync(track, msg => StatusChanged?.Invoke(msg), ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                return;

            var reader = OpenAndVerifyReaderWithHeal(localFile, out var failureDetail);
            if (reader is null && string.IsNullOrEmpty(track.LocalFilePath))
            {
                _resolver.InvalidateCache(track.Id);
                _resolver.InvalidateFile(localFile);
                localFile = await ResolveAudioFileWithRedundancyAsync(track, msg => StatusChanged?.Invoke(msg), ct).ConfigureAwait(false);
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
                        altFile = await DownloadDirectStreamToCacheAsync(track.Id, alt.DirectStreamUrl, ct).ConfigureAwait(false);

                    if (!string.IsNullOrEmpty(altFile))
                    {
                        reader = OpenAndVerifyReaderWithHeal(altFile, out failureDetail);
                        if (reader is null)
                            _resolver.InvalidateFile(altFile);
                    }
                }
            }

            if (reader is null)
            {
                var ext = Path.GetExtension(localFile).TrimStart('.').ToUpperInvariant();
                var detail = string.IsNullOrWhiteSpace(failureDetail)
                    ? (string.IsNullOrWhiteSpace(ext) ? string.Empty : $" ({ext})")
                    : $" ({(string.IsNullOrWhiteSpace(ext) ? string.Empty : ext + " · ")}{failureDetail})";
                throw new InvalidDataException($"Formato de áudio não suportado pelo Windows Media Foundation{detail}.");
            }

            if (ct.IsCancellationRequested)
            {
                reader.Dispose();
                return;
            }

            EqualizerSampleProvider eqProvider;
            lock (_sync)
            {
                eqProvider = new EqualizerSampleProvider(reader.ToSampleProvider(), _eqSettings);
            }

            var waveOut = new WaveOutEvent { DesiredLatency = 140 };
            waveOut.Init(eqProvider);
            waveOut.Volume = _isMuted ? 0f : (float)_volume;
            waveOut.PlaybackStopped += OnWaveOutPlaybackStopped;

            lock (_sync)
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    waveOut.PlaybackStopped -= OnWaveOutPlaybackStopped;
                    waveOut.Dispose();
                    reader.Dispose();
                    _isLoading = false;
                    return;
                }

                _manualStop = false;
                _reader = reader;
                _eqProvider = eqProvider;
                _waveOut = waveOut;
                _isLoading = false;
                _isPlaying = true;
                waveOut.Play();
                StartTimerLocked();
            }

            StatusChanged?.Invoke(null);
            TrackChanged?.Invoke(track);
            PlaybackStateChanged?.Invoke(true);
        }
        catch (OperationCanceledException)
        {
            lock (_sync) { _isLoading = false; }
        }
        catch (Exception ex)
        {
            ClearLoadingWithStatus($"Áudio: {ex.Message}");
            PlaybackStateChanged?.Invoke(false);
        }
    }

    private async Task<string> ResolveAudioFileWithRedundancyAsync(Track track, Action<string>? onStatus, CancellationToken ct)
    {
        // Layer 1: Direct local offline file (0ms, zero network)
        if (!string.IsNullOrEmpty(track.LocalFilePath) && File.Exists(track.LocalFilePath))
            return track.LocalFilePath;

        // Layer 2: Persistent local audio cache (0ms, zero network)
        var cached = _resolver.TryGetCachedFile(track.Id);
        if (cached is not null)
            return cached;

        // Direct HTTP stream (e.g. Audius track)
        if (!string.IsNullOrEmpty(track.DirectStreamUrl))
            return await DownloadDirectStreamToCacheAsync(track.Id, track.DirectStreamUrl, ct).ConfigureAwait(false);

        var isNativeYouTube = track.SourceId == "youtube-music" && !track.Id.StartsWith("sp:", StringComparison.OrdinalIgnoreCase);

        // Layer 3: Primary streaming resolution (Local Match -> YouTube Music -> yt-dlp search)
        try
        {
            if (isNativeYouTube)
            {
                return await _resolver.GetOrDownloadAsync(track.Id, onStatus, ct).ConfigureAwait(false);
            }

            // Spotify / Custom imported track: check Local library match or YouTube Music match first
            if (_fallbackResolver is not null)
            {
                onStatus?.Invoke("Buscando fonte de áudio...");
                var match = await _fallbackResolver(track, false, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(match.LocalFilePath) && File.Exists(match.LocalFilePath))
                    return match.LocalFilePath;

                if (!string.IsNullOrEmpty(match.ResolvedYouTubeVideoId))
                {
                    var ytCached = _resolver.TryGetCachedFile(match.ResolvedYouTubeVideoId);
                    if (ytCached is not null)
                        return ytCached;

                    return await _resolver.GetOrDownloadAsync(match.ResolvedYouTubeVideoId, onStatus, ct).ConfigureAwait(false);
                }

                if (!string.IsNullOrEmpty(match.DirectStreamUrl))
                    return await DownloadDirectStreamToCacheAsync(track.Id, match.DirectStreamUrl, ct).ConfigureAwait(false);
            }

            // Direct yt-dlp search fallback (works even without YT login!)
            var searchQuery = $"{track.Artist} - {track.Title} audio".Trim();
            return await _resolver.GetOrDownloadByQueryAsync(track.Id, searchQuery, onStatus, ct).ConfigureAwait(false);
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
                return alt.LocalFilePath;

            if (!string.IsNullOrEmpty(alt.DirectStreamUrl))
                return await DownloadDirectStreamToCacheAsync(track.Id, alt.DirectStreamUrl, ct).ConfigureAwait(false);

            throw;
        }
    }

    private async Task<string> DownloadDirectStreamToCacheAsync(string trackId, string url, CancellationToken ct)
    {
        var cached = _resolver.TryGetCachedFile(trackId);
        if (cached is not null)
            return cached;

        StatusChanged?.Invoke("Baixando faixa livre...");
        var safeId = YtDlpStreamResolver.SanitizeCacheKey(trackId);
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

    private MediaFoundationReader? OpenAndVerifyReaderWithHeal(string filePath, out string? failureDetail)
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

    private static MediaFoundationReader? OpenAndVerifyReader(string filePath, out string? failureDetail)
    {
        MediaFoundationReader? reader = null;
        try
        {
            reader = new MediaFoundationReader(filePath);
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

                if (_resolver.TryGetCachedFile(track.Id) is not null)
                    continue;

                var file = await ResolveAudioFileWithRedundancyAsync(track, onStatus: null, ct).ConfigureAwait(false);

                // Validate cached file silently so only playable tracks stay in cache
                using var check = OpenAndVerifyReaderWithHeal(file, out _);
                if (check is null && string.IsNullOrEmpty(track.LocalFilePath))
                {
                    _resolver.InvalidateCache(track.Id);
                    _resolver.InvalidateFile(file);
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

    private void OnWaveOutPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool shouldTriggerEnded;
        lock (_sync)
        {
            if (_manualStop || _disposed)
                return;

            var wasPlaying = _isPlaying;
            _isPlaying = false;
            StopTimerLocked();

            // Natural EOF: WaveOut stopped while playing with no manual stop/pause and no error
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
        WaveOutEvent? oldOut;
        MediaFoundationReader? oldReader;

        lock (_sync)
        {
            ctsToCancel = _loadCts;
            _loadCts = null;

            _manualStop = true;
            _isLoading = false;
            _isPlaying = false;
            StopTimerLocked();

            oldOut = _waveOut;
            _waveOut = null;

            oldReader = _reader;
            _reader = null;
            _eqProvider = null;
        }

        try { ctsToCancel?.Cancel(); } catch { }
        ctsToCancel?.Dispose();

        if (oldOut is not null)
        {
            oldOut.PlaybackStopped -= OnWaveOutPlaybackStopped;
            try { oldOut.Stop(); } catch { }
            oldOut.Dispose();
        }

        oldReader?.Dispose();
    }

    private void ApplyVolumeLocked()
    {
        lock (_sync)
        {
            if (_waveOut is not null)
                _waveOut.Volume = _isMuted ? 0f : (float)_volume;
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

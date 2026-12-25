using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Ultra-lightweight, zero-dependency Discord Rich Presence client over local Discord IPC pipe.
/// Displays "Listening to <Track>" on Aoidos with real album artwork, artist, and live synced progress bar.
/// Uses 0 MB idle RAM and zero background polling loops when Discord is not running.
/// </summary>
public sealed class DiscordRichPresenceService : IDisposable
{
    /// <summary>
    /// Public Discord Application ID for "Aoidos" (set once from discord.com/developers/applications).
    /// Application IDs are public (not secrets) and work for unlimited users with zero OAuth needed.
    /// </summary>
    public const string DefaultApplicationId = "1586124438569484438";

    private const int OpHandshake = 0;
    private const int OpFrame = 1;
    private const int OpClose = 2;

    private readonly IAudioEngine _engine;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private Stream? _pipe;
    private string _applicationId;
    private bool _enabled;
    private bool _isConnected;
    private Track? _lastTrack;
    private bool _lastPlaying;
    private DateTimeOffset _lastExpectedStartUtc;
    private DateTimeOffset _lastReconnectAttemptUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public DiscordRichPresenceService(IAudioEngine engine, bool enabled, string? customApplicationId)
    {
        _engine = engine;
        _enabled = enabled;
        _applicationId = ResolveClientId(customApplicationId);

        _engine.TrackChanged += OnTrackChanged;
        _engine.PlaybackStateChanged += OnPlaybackStateChanged;
        _engine.PositionChanged += OnPositionChanged;
    }

    public bool IsEnabled => _enabled;
    public bool HasApplicationId => !string.IsNullOrWhiteSpace(_applicationId);
    public string ApplicationId => _applicationId;

    public void Configure(bool enabled, string? customApplicationId)
    {
        var newAppId = ResolveClientId(customApplicationId);
        var appIdChanged = !string.Equals(newAppId, _applicationId, StringComparison.Ordinal);

        _enabled = enabled;
        _applicationId = newAppId;

        if (!_enabled || string.IsNullOrWhiteSpace(_applicationId))
        {
            _ = ClearAndDisconnectAsync();
            return;
        }

        if (appIdChanged)
        {
            _ = Task.Run(async () =>
            {
                await ClearAndDisconnectAsync().ConfigureAwait(false);
                await SyncNowAsync(forceReconnect: true).ConfigureAwait(false);
            });
            return;
        }

        _ = SyncNowAsync(forceReconnect: true);
    }

    private void OnTrackChanged(Track? track)
    {
        _lastTrack = track;
        if (_enabled && !_disposed)
            _ = SyncNowAsync(forceReconnect: true);
    }

    private void OnPlaybackStateChanged(bool isPlaying)
    {
        _lastPlaying = isPlaying;
        if (_enabled && !_disposed)
            _ = SyncNowAsync(forceReconnect: isPlaying);
    }

    private void OnPositionChanged(TimeSpan pos)
    {
        if (!_enabled || !_isConnected || !_lastPlaying || _lastTrack is null || _disposed)
            return;

        // Detect manual seek (drift > 2.8s from expected timeline) and resync Discord progress bar
        var expectedPos = DateTimeOffset.UtcNow - _lastExpectedStartUtc;
        if (Math.Abs((pos - expectedPos).TotalSeconds) > 2.8)
            _ = SyncNowAsync(forceReconnect: false);
    }

    private async Task SyncNowAsync(bool forceReconnect)
    {
        if (_disposed || !_enabled || string.IsNullOrWhiteSpace(_applicationId))
            return;

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !_enabled)
                return;

            var track = _engine.CurrentTrack ?? _lastTrack;
            var isPlaying = _engine.IsPlaying;

            if (track is null || !isPlaying)
            {
                if (_isConnected)
                    await SendClearActivityLockedAsync().ConfigureAwait(false);
                return;
            }

            if (!_isConnected)
            {
                var now = DateTimeOffset.UtcNow;
                if (!forceReconnect && (now - _lastReconnectAttemptUtc).TotalSeconds < 15)
                    return;

                _lastReconnectAttemptUtc = now;
                if (!await TryConnectLockedAsync().ConfigureAwait(false))
                    return;
            }

            var position = _engine.Position;
            var duration = _engine.Duration > TimeSpan.Zero ? _engine.Duration : track.Duration;
            var startUtc = DateTimeOffset.UtcNow - position;
            var endUtc = duration > TimeSpan.FromSeconds(5) ? startUtc + duration : (DateTimeOffset?)null;
            _lastExpectedStartUtc = startUtc;

            var coverUrl = !string.IsNullOrWhiteSpace(track.ArtworkUrl) &&
                           (track.ArtworkUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                            track.ArtworkUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                ? track.ArtworkUrl
                : null;

            var payload = new RpcFrame
            {
                Cmd = "SET_ACTIVITY",
                Nonce = Guid.NewGuid().ToString("N"),
                Args = new SetActivityArgs
                {
                    Pid = Environment.ProcessId,
                    Activity = new RpcActivity
                    {
                        Type = 2, // Listening ("Ouvindo ...")
                        StatusDisplayType = 2, // Show track title in member status line
                        Details = ClampRpcString(track.Title, 128),
                        State = ClampRpcString(track.Artist, 128),
                        Timestamps = new RpcTimestamps
                        {
                            Start = startUtc.ToUnixTimeSeconds(),
                            End = endUtc?.ToUnixTimeSeconds()
                        },
                        Assets = new RpcAssets
                        {
                            LargeImage = coverUrl ?? "aoidos",
                            LargeText = ClampRpcString(
                                string.IsNullOrWhiteSpace(track.Album) ? "Aoidos" : track.Album,
                                128),
                            SmallImage = "aoidos",
                            SmallText = "Aoidos"
                        },
                        Buttons =
                        [
                            new RpcButton
                            {
                                Label = "Ouvir no Aoidos",
                                Url = "https://github.com/IanShinju/Aoidos"
                            }
                        ]
                    }
                }
            };

            var json = JsonSerializer.Serialize(payload, JsonOpts);
            await WriteFrameLockedAsync(OpFrame, json).ConfigureAwait(false);
            _ = await TryReadFrameLockedAsync(timeoutMs: 600).ConfigureAwait(false);
        }
        catch
        {
            DisconnectLocked();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task ClearAndDisconnectAsync()
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isConnected)
                await SendClearActivityLockedAsync().ConfigureAwait(false);
            DisconnectLocked();
        }
        catch
        {
            DisconnectLocked();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task SendClearActivityLockedAsync()
    {
        var clearJson = JsonSerializer.Serialize(new
        {
            cmd = "SET_ACTIVITY",
            args = new { pid = Environment.ProcessId, activity = (object?)null },
            nonce = Guid.NewGuid().ToString("N")
        });
        await WriteFrameLockedAsync(OpFrame, clearJson).ConfigureAwait(false);
        _ = await TryReadFrameLockedAsync(timeoutMs: 400).ConfigureAwait(false);
    }

    private async Task<bool> TryConnectLockedAsync()
    {
        DisconnectLocked();

        for (int i = 0; i < 10; i++)
        {
            Stream? candidate = null;
            try
            {
                candidate = await OpenDiscordIpcStreamAsync(i).ConfigureAwait(false);
                if (candidate is null)
                    continue;

                _pipe = candidate;
                var handshake = JsonSerializer.Serialize(new { v = 1, client_id = _applicationId });
                await WriteFrameLockedAsync(OpHandshake, handshake).ConfigureAwait(false);

                var reply = await TryReadFrameLockedAsync(timeoutMs: 1500).ConfigureAwait(false);
                if (reply is not null && reply.Contains("READY", StringComparison.OrdinalIgnoreCase))
                {
                    _isConnected = true;
                    return true;
                }

                DisconnectLocked();
            }
            catch
            {
                candidate?.Dispose();
                DisconnectLocked();
            }
        }

        return false;
    }

    private static async Task<Stream?> OpenDiscordIpcStreamAsync(int index)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", $"discord-ipc-{index}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                using var cts = new CancellationTokenSource(250);
                await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                pipe.Dispose();
                return null;
            }
        }

        // Linux / macOS Unix domain socket fallback
        var dirs = new[]
        {
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
            Environment.GetEnvironmentVariable("TMPDIR"),
            Environment.GetEnvironmentVariable("TMP"),
            "/tmp"
        };

        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            var socketPath = Path.Combine(dir, $"discord-ipc-{index}");
            if (!File.Exists(socketPath))
                continue;

            var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                using var cts = new CancellationTokenSource(250);
                await sock.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cts.Token).ConfigureAwait(false);
                return new NetworkStream(sock, ownsSocket: true);
            }
            catch
            {
                sock.Dispose();
            }
        }

        return null;
    }

    private async Task WriteFrameLockedAsync(int opcode, string json)
    {
        if (_pipe is null)
            return;

        var payload = Encoding.UTF8.GetBytes(json);
        var buffer = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), payload.Length);
        Buffer.BlockCopy(payload, 0, buffer, 8, payload.Length);

        using var cts = new CancellationTokenSource(1200);
        await _pipe.WriteAsync(buffer, cts.Token).ConfigureAwait(false);
        await _pipe.FlushAsync(cts.Token).ConfigureAwait(false);
    }

    private async Task<string?> TryReadFrameLockedAsync(int timeoutMs)
    {
        if (_pipe is null)
            return null;

        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var header = new byte[8];
            if (!await ReadExactAsync(_pipe, header, cts.Token).ConfigureAwait(false))
                return null;

            var len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
            if (len <= 0 || len > 131_072)
                return null;

            var body = new byte[len];
            if (!await ReadExactAsync(_pipe, body, cts.Token).ConfigureAwait(false))
                return null;

            return Encoding.UTF8.GetString(body);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read <= 0)
                return false;
            offset += read;
        }
        return true;
    }

    private void DisconnectLocked()
    {
        _isConnected = false;
        if (_pipe is not null)
        {
            try
            {
                var closeHeader = new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(closeHeader.AsSpan(0, 4), OpClose);
                _pipe.Write(closeHeader, 0, 8);
            }
            catch { }
            try { _pipe.Dispose(); } catch { }
            _pipe = null;
        }
    }

    private static string ResolveClientId(string? customId)
    {
        var trimmed = customId?.Trim();
        return !string.IsNullOrWhiteSpace(trimmed) ? trimmed : DefaultApplicationId;
    }

    private static string ClampRpcString(string text, int maxLen)
    {
        var clean = string.IsNullOrWhiteSpace(text) ? "Aoidos" : text.Trim();
        if (clean.Length < 2) clean = clean.PadRight(2); // Discord rejects 1-char strings
        return clean.Length <= maxLen ? clean : clean[..(maxLen - 1)] + "…";
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _engine.TrackChanged -= OnTrackChanged;
        _engine.PlaybackStateChanged -= OnPlaybackStateChanged;
        _engine.PositionChanged -= OnPositionChanged;

        try
        {
            if (_ioLock.Wait(500))
            {
                try { DisconnectLocked(); }
                finally { _ioLock.Release(); }
            }
        }
        catch { }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed class RpcFrame
    {
        [JsonPropertyName("cmd")] public string Cmd { get; init; } = "SET_ACTIVITY";
        [JsonPropertyName("args")] public SetActivityArgs Args { get; init; } = new();
        [JsonPropertyName("nonce")] public string Nonce { get; init; } = string.Empty;
    }

    private sealed class SetActivityArgs
    {
        [JsonPropertyName("pid")] public int Pid { get; init; }
        [JsonPropertyName("activity")] public RpcActivity? Activity { get; init; }
    }

    private sealed class RpcActivity
    {
        [JsonPropertyName("type")] public int Type { get; init; } = 2;
        [JsonPropertyName("status_display_type")] public int StatusDisplayType { get; init; } = 2;
        [JsonPropertyName("details")] public string Details { get; init; } = string.Empty;
        [JsonPropertyName("state")] public string State { get; init; } = string.Empty;
        [JsonPropertyName("timestamps")] public RpcTimestamps? Timestamps { get; init; }
        [JsonPropertyName("assets")] public RpcAssets? Assets { get; init; }
        [JsonPropertyName("buttons")] public RpcButton[]? Buttons { get; init; }
    }

    private sealed class RpcTimestamps
    {
        [JsonPropertyName("start")] public long Start { get; init; }
        [JsonPropertyName("end")] public long? End { get; init; }
    }

    private sealed class RpcAssets
    {
        [JsonPropertyName("large_image")] public string? LargeImage { get; init; }
        [JsonPropertyName("large_text")] public string? LargeText { get; init; }
        [JsonPropertyName("small_image")] public string? SmallImage { get; init; }
        [JsonPropertyName("small_text")] public string? SmallText { get; init; }
    }

    private sealed class RpcButton
    {
        [JsonPropertyName("label")] public string Label { get; init; } = string.Empty;
        [JsonPropertyName("url")] public string Url { get; init; } = string.Empty;
    }
}

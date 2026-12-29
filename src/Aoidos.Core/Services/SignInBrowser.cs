using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aoidos.Core.Services;

/// <summary>
/// A window of a browser the user already has, for signing in when the Windows helper is not available.
/// It has a profile of its own, apart from the user's, and the app talks to it over the DevTools protocol.
/// </summary>
public sealed class SignInBrowser : IAsyncDisposable
{
    private static readonly string[] LinuxPrograms =
    [
        "google-chrome-stable", "google-chrome", "chromium", "chromium-browser",
        "brave-browser", "brave", "microsoft-edge-stable", "microsoft-edge", "vivaldi-stable", "vivaldi"
    ];

    private static readonly string[] FlatpakIds =
        ["com.google.Chrome", "org.chromium.Chromium", "com.brave.Browser", "com.microsoft.Edge"];

    /// <summary>A browser based on Chromium, which is what lets the app read the session once the user signs in.</summary>
    public static string? Find() => Candidates().FirstOrDefault(File.Exists);

    private static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            string[] roots =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            ];
            string[] programs = [@"Google\Chrome\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe"];
            return programs.SelectMany(_ => roots, (program, root) => Path.Combine(root, program));
        }

        if (OperatingSystem.IsMacOS())
        {
            return ["/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/Applications/Chromium.app/Contents/MacOS/Chromium"];
        }

        var folders = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append("/snap/bin");
        string[] flatpakFolders = ["/var/lib/flatpak/exports/bin", Path.Combine(DataFolder, "flatpak/exports/bin")];
        return LinuxPrograms.SelectMany(_ => folders, (program, folder) => Path.Combine(folder, program))
            .Concat(FlatpakIds.SelectMany(_ => flatpakFolders, (id, folder) => Path.Combine(folder, id)));
    }

    private readonly Process _process;
    private readonly ClientWebSocket _socket;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly Task _receiving;
    private int _lastId;

    private SignInBrowser(Process process, ClientWebSocket socket)
    {
        _process = process;
        _socket = socket;
        _receiving = ReceiveAsync();
    }

    /// <summary>Raised for each event of the domains that were enabled, one at a time.</summary>
    public event Action<string, JsonNode>? EventReceived;

    /// <summary>False once the user closes the window.</summary>
    public bool IsOpen => !_process.HasExited && !_receiving.IsCompleted;

    /// <summary>Returns null if the browser did not open.</summary>
    public static async Task<SignInBrowser?> OpenAsync(string browserPath, string url, CancellationToken ct = default)
    {
        var profile = GetProfileFolder(browserPath);
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(profile);
        else
            Directory.CreateDirectory(profile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var port = GetFreePort();
        var process = Process.Start(browserPath,
        [
            $"--user-data-dir={profile}",
            $"--remote-debugging-port={port}",
            "--no-first-run",
            "--no-default-browser-check",
            "--mute-audio",
            "--window-size=520,720",
            $"--app={url}"
        ]);

        ClientWebSocket? socket = null;
        try
        {
            socket = await ConnectAsync(process, port, ct).ConfigureAwait(false);
            return socket is null ? null : new SignInBrowser(process, socket);
        }
        finally
        {
            if (socket is null)
                await CloseAsync(process).ConfigureAwait(false);
        }
    }

    /// <summary>Sends a command to the browser, or to one page when <paramref name="page"/> is given.</summary>
    /// <exception cref="WebSocketException">The window was closed.</exception>
    public async Task<JsonNode?> SendAsync(string method, object? parameters = null, string? page = null, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            var command = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = JsonSerializer.SerializeToNode(parameters ?? new { }) };
            if (page is not null)
                command["sessionId"] = page;

            await _sendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(command), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }

            await Task.WhenAny(answer.Task, _receiving).WaitAsync(ct).ConfigureAwait(false);
            if (!answer.Task.IsCompleted)
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
            return await answer.Task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, ex);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Starts talking to the window's page and returns the name to use in <see cref="SendAsync"/>.</summary>
    public async Task<string?> AttachToPageAsync(CancellationToken ct = default)
    {
        var targets = await SendAsync("Target.getTargets", ct: ct).ConfigureAwait(false);
        var page = targets?["targetInfos"]?.AsArray().FirstOrDefault(t => t?["type"]?.GetValue<string>() == "page");
        if (page?["targetId"]?.GetValue<string>() is not { } targetId)
            return null;

        var attached = await SendAsync("Target.attachToTarget", new { targetId, flatten = true }, ct: ct).ConfigureAwait(false);
        return attached?["sessionId"]?.GetValue<string>();
    }

    public async Task<string> GetUserAgentAsync(CancellationToken ct = default)
    {
        var version = await SendAsync("Browser.getVersion", ct: ct).ConfigureAwait(false);
        return version?["userAgent"]?.GetValue<string>() ?? string.Empty;
    }

    public async Task<JsonArray> GetCookiesAsync(CancellationToken ct = default)
    {
        var answer = await SendAsync("Storage.getCookies", ct: ct).ConfigureAwait(false);
        return answer?["cookies"]?.AsArray() ?? [];
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendAsync("Browser.close", ct: patience.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Already closed
        }

        await CloseAsync(_process).ConfigureAwait(false);
        _socket.Dispose();
        await _receiving.ConfigureAwait(false);
        _sendGate.Dispose();
    }

    private async Task ReceiveAsync()
    {
        var buffer = new byte[16_384];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult part;
                do
                {
                    part = await _socket.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                    message.Write(buffer, 0, part.Count);
                }
                while (!part.EndOfMessage);

                if (part.MessageType == WebSocketMessageType.Close)
                    return;

                var node = JsonNode.Parse(message.ToArray());
                if (node?["id"]?.GetValue<int>() is { } id)
                {
                    if (_pending.TryRemove(id, out var answer))
                        answer.TrySetResult(node["result"]);
                }
                else if (node?["method"]?.GetValue<string>() is { } method && node["params"] is { } parameters)
                {
                    EventReceived?.Invoke(method, parameters);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or JsonException)
        {
            // The window was closed
        }
        finally
        {
            foreach (var answer in _pending.Values)
                answer.TrySetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));
        }
    }

    private static string DataFolder => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Browsers installed as snap or flatpak can only write to folders of their own.</summary>
    private static string GetProfileFolder(string browserPath)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var target = File.ResolveLinkTarget(browserPath, returnFinalTarget: true)?.FullName ?? browserPath;
        var isUbuntuChromium = OperatingSystem.IsLinux() && Path.GetFileName(browserPath) == "chromium-browser" && Directory.Exists("/snap/chromium");
        if (browserPath.StartsWith("/snap/") || target.StartsWith("/snap/") || isUbuntuChromium)
            return Path.Combine(home, "snap", "chromium", "common", "aoidos-login");
        if (browserPath.Contains("/flatpak/"))
            return Path.Combine(home, ".var", "app", Path.GetFileName(browserPath), "data", "aoidos-login");
        return Path.Combine(DataFolder, "Aoidos", "BrowserProfile");
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<ClientWebSocket?> ConnectAsync(Process browser, int port, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (int attempt = 0; attempt < 60 && !browser.HasExited; attempt++)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            try
            {
                var info = await http.GetFromJsonAsync<JsonObject>($"http://127.0.0.1:{port}/json/version", ct).ConfigureAwait(false);
                var socket = new ClientWebSocket();
                await socket.ConnectAsync(new Uri(info!["webSocketDebuggerUrl"]!.GetValue<string>()), ct).ConfigureAwait(false);
                return socket;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // Still starting
            }
        }
        return null;
    }

    private static async Task CloseAsync(Process process)
    {
        using (process)
        {
            try
            {
                using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(patience.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}

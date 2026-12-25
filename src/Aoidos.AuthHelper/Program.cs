using System.Net.Http.Headers;
using System.Text.Json;
using Aoidos.Core.Spotify;
using Aoidos.Core.YouTube;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Aoidos.AuthHelper;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args.Any(a => a.Equals("--spotify-refresh", StringComparison.OrdinalIgnoreCase)))
        {
            using var form = new SpotifySignInForm(silentRefresh: true);
            Application.Run(form);
            return form.SignedInSuccessfully ? 0 : 1;
        }

        if (args.Any(a => a.Equals("--spotify", StringComparison.OrdinalIgnoreCase)))
        {
            using var form = new SpotifySignInForm(silentRefresh: false);
            Application.Run(form);
            return form.SignedInSuccessfully ? 0 : 1;
        }

        using var ytForm = new YouTubeSignInForm();
        Application.Run(ytForm);
        return ytForm.SignedInSuccessfully ? 0 : 1;
    }
}

/// <summary>
/// Disposable Google Sign-In helper for YouTube Music.
/// Uses a dedicated persistent AuthProfile folder (%LocalAppData%\Aoidos\AuthProfile) so reconnecting
/// refreshes cookies in ~1 second without re-entering passwords, then exits immediately (0 MB RAM in Desktop).
/// </summary>
internal sealed class YouTubeSignInForm : Form
{
    private const string LoginUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&uilel=3&passive=true&continue=https%3A%2F%2Fmusic.youtube.com%2F&hl=pt-BR";

    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _cookiePollTimer;
    private bool _capturing;

    public bool SignedInSuccessfully { get; private set; }

    public YouTubeSignInForm()
    {
        Text = "Aoidos — Entrar com Google";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Width = 500;
        Height = 660;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(12, 14, 17);
        ForeColor = Color.FromArgb(228, 231, 236);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(420, 520);

        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = Color.FromArgb(15, 18, 22),
            Padding = new Padding(14, 0, 14, 0)
        };

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Entre com sua conta Google — esta janela fecha automaticamente.",
            ForeColor = Color.FromArgb(156, 165, 179),
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleLeft
        };

        header.Controls.Add(_statusLabel);
        Controls.Add(_webView);
        Controls.Add(header);

        _cookiePollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _cookiePollTimer.Tick += async (_, _) => await TryCaptureSessionAsync();

        Load += OnFormLoadAsync;
        FormClosed += OnFormClosedCleanup;
    }

    private async void OnFormLoadAsync(object? sender, EventArgs e)
    {
        try
        {
            var profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Aoidos",
                "AuthProfile");
            Directory.CreateDirectory(profileDir);

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: profileDir);
            await _webView.EnsureCoreWebView2Async(env);

            _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _webView.CoreWebView2.NavigationCompleted += async (_, _) => await TryCaptureSessionAsync();
            _webView.CoreWebView2.SourceChanged += async (_, _) => await TryCaptureSessionAsync();

            _webView.CoreWebView2.Navigate(LoginUrl);
            _cookiePollTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Não foi possível abrir o login do Windows (WebView2).\n\nDetalhes: {ex.Message}",
                "Aoidos — Login",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            Close();
        }
    }

    private async Task TryCaptureSessionAsync()
    {
        if (_capturing || SignedInSuccessfully || _webView.CoreWebView2 is null)
            return;

        var currentUrl = _webView.CoreWebView2.Source ?? string.Empty;
        if (!currentUrl.StartsWith("https://music.youtube.com", StringComparison.OrdinalIgnoreCase))
            return;

        _capturing = true;
        try
        {
            var cookies = await _webView.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            var hasAuthCookie = cookies.Any(c =>
                c.Name.Equals("SAPISID", StringComparison.OrdinalIgnoreCase) ||
                c.Name.Equals("__Secure-3PAPISID", StringComparison.OrdinalIgnoreCase));

            if (!hasAuthCookie)
                return;

            var ua = _webView.CoreWebView2.Settings.UserAgent;
            if (string.IsNullOrWhiteSpace(ua))
                ua = YouTubeAuthSession.DefaultUserAgent;

            var cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            var session = new YouTubeAuthSession
            {
                CookieHeader = cookieHeader,
                UserAgent = ua,
                SavedAt = DateTimeOffset.UtcNow
            };

            if (!session.IsValid)
                return;

            _statusLabel.Text = "Validando sessão...";
            _statusLabel.ForeColor = Color.FromArgb(127, 168, 155);

            var store = new LocalSessionStore();
            using var verifier = new YtMusicInnerTubeClient(session, store);
            var verify = await verifier.VerifyAndConnectAsync(session);
            if (!verify.Success)
                return;

            store.Save(session);

            SignedInSuccessfully = true;
            _cookiePollTimer.Stop();
            Close();
        }
        catch
        {
            // Retry on next poll
        }
        finally
        {
            _capturing = false;
        }
    }

    private void OnFormClosedCleanup(object? sender, FormClosedEventArgs e)
    {
        _cookiePollTimer.Stop();
        _cookiePollTimer.Dispose();
        _webView.Dispose();
    }
}

/// <summary>
/// 1-click disposable Spotify Sign-In helper (zero Developer Dashboard, zero Client ID).
/// Opens accounts.spotify.com -> open.spotify.com, captures the authenticated session cookie (sp_dc)
/// and first-party Web Player Bearer token, saves encrypted via Windows DPAPI, and closes immediately.
/// Also supports --spotify-refresh (silent hidden window) to renew expired tokens transparently.
/// </summary>
internal sealed class SpotifySignInForm : Form
{
    private const string LoginUrl =
        "https://accounts.spotify.com/login?continue=https%3A%2F%2Fopen.spotify.com%2F";
    private const string OpenSpotifyUrl = "https://open.spotify.com/";

    private readonly bool _silentRefresh;
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly System.Windows.Forms.Timer? _silentTimeoutTimer;
    private readonly Dictionary<string, string> _capturedHashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _capturedVariables = new(StringComparer.OrdinalIgnoreCase);
    private string? _capturedBearerToken;
    private string? _capturedClientToken;
    private bool _visitedLikedPage;
    private int _validationAttempts;
    private bool _finalizing;

    public bool SignedInSuccessfully { get; private set; }

    public SpotifySignInForm(bool silentRefresh)
    {
        _silentRefresh = silentRefresh;
        Text = "Aoidos — Entrar no Spotify";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Color.FromArgb(12, 14, 17);
        ForeColor = Color.FromArgb(228, 231, 236);

        if (silentRefresh)
        {
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(320, 240);
            Opacity = 0;

            _silentTimeoutTimer = new System.Windows.Forms.Timer { Interval = 16000 };
            _silentTimeoutTimer.Tick += (_, _) => Close();
        }
        else
        {
            Width = 520;
            Height = 680;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(420, 520);
        }

        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = Color.FromArgb(15, 18, 22),
            Padding = new Padding(14, 0, 14, 0)
        };

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Entre na sua conta Spotify — esta janela fecha sozinha assim que conectar.",
            ForeColor = Color.FromArgb(156, 165, 179),
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleLeft
        };

        header.Controls.Add(_statusLabel);
        Controls.Add(_webView);
        Controls.Add(header);

        _pollTimer = new System.Windows.Forms.Timer { Interval = 900 };
        _pollTimer.Tick += async (_, _) => await TryFinalizeCaptureAsync();

        Load += OnFormLoadAsync;
        FormClosed += OnFormClosedCleanup;
    }

    private async void OnFormLoadAsync(object? sender, EventArgs e)
    {
        try
        {
            var profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Aoidos",
                "AuthProfile");
            Directory.CreateDirectory(profileDir);

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: profileDir);
            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;

            // Intercept Spotify's own first-party Bearer token & client-token once the user is signed in
            core.AddWebResourceRequestedFilter("https://api.spotify.com/*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://api-partner.spotify.com/*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://spclient.wg.spotify.com/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;

            core.Navigate(_silentRefresh ? OpenSpotifyUrl : LoginUrl);
            _pollTimer.Start();
            _silentTimeoutTimer?.Start();
        }
        catch (Exception ex)
        {
            if (!_silentRefresh)
            {
                MessageBox.Show(
                    $"Não foi possível abrir o login do Spotify (WebView2).\n\nDetalhes: {ex.Message}",
                    "Aoidos — Spotify",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            Close();
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (e.Request.Headers.Contains("Authorization"))
            {
                var auth = e.Request.Headers.GetHeader("Authorization");
                if (!string.IsNullOrWhiteSpace(auth) &&
                    auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var token = auth["Bearer ".Length..].Trim();
                    if (token.Length > 30)
                        _capturedBearerToken = token;
                }
            }

            if (e.Request.Headers.Contains("client-token"))
            {
                var ct = e.Request.Headers.GetHeader("client-token");
                if (!string.IsNullOrWhiteSpace(ct) && ct.Length > 20)
                    _capturedClientToken = ct.Trim();
            }

            // Capture live Pathfinder v2 GraphQL persisted query hashes directly from Spotify Web Player!
            if (e.Request.Uri.Contains("/pathfinder/v2/query", StringComparison.OrdinalIgnoreCase) &&
                e.Request.Content is not null)
            {
                using var ms = new MemoryStream();
                e.Request.Content.CopyTo(ms);
                if (e.Request.Content.CanSeek)
                    e.Request.Content.Position = 0;

                if (ms.Length > 10 && ms.Length < 131_072)
                {
                    using var doc = JsonDocument.Parse(ms.ToArray());
                    var root = doc.RootElement;
                    if (root.TryGetProperty("operationName", out var opEl) && opEl.ValueKind == JsonValueKind.String &&
                        root.TryGetProperty("extensions", out var extEl) &&
                        extEl.TryGetProperty("persistedQuery", out var pqEl) &&
                        pqEl.TryGetProperty("sha256Hash", out var hashEl) && hashEl.ValueKind == JsonValueKind.String)
                    {
                        var op = opEl.GetString();
                        var hash = hashEl.GetString();
                        if (!string.IsNullOrWhiteSpace(op) && !string.IsNullOrWhiteSpace(hash))
                        {
                            string? varsJson = root.TryGetProperty("variables", out var vEl) ? vEl.GetRawText() : null;
                            lock (_capturedHashes)
                            {
                                _capturedHashes[op] = hash;
                                if (!string.IsNullOrWhiteSpace(varsJson) && varsJson.Length < 8192)
                                    _capturedVariables[op] = varsJson;
                            }
                        }
                    }
                }
            }
        }
        catch { }
    }

    private async Task TryFinalizeCaptureAsync()
    {
        if (_finalizing || SignedInSuccessfully || _webView.CoreWebView2 is null)
            return;

        var currentUrl = _webView.CoreWebView2.Source ?? string.Empty;
        if (!currentUrl.StartsWith("https://open.spotify.com", StringComparison.OrdinalIgnoreCase))
            return;

        _finalizing = true;
        try
        {
            var cookies = await _webView.CoreWebView2.CookieManager.GetCookiesAsync("https://open.spotify.com");
            var spDc = cookies.FirstOrDefault(c => c.Name.Equals("sp_dc", StringComparison.OrdinalIgnoreCase))?.Value;
            if (string.IsNullOrWhiteSpace(spDc))
                return; // Still anonymous / not signed in yet

            var token = _capturedBearerToken;
            var clientToken = _capturedClientToken ?? string.Empty;
            var ua = _webView.CoreWebView2.Settings.UserAgent ?? string.Empty;

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(clientToken))
            {
                if (++_validationAttempts == 4)
                    _webView.CoreWebView2.Reload();
                return;
            }

            // Wait briefly until libraryV3/home hashes are captured, and hop once to /collection/tracks to capture fetchLibraryTracks
            bool hasLibraryHash;
            bool hasLikedHash;
            lock (_capturedHashes)
            {
                hasLibraryHash = _capturedHashes.ContainsKey("libraryV3");
                hasLikedHash = _capturedHashes.ContainsKey("fetchLibraryTracks");
            }

            if (!_visitedLikedPage && (hasLibraryHash || _validationAttempts >= 3))
            {
                _visitedLikedPage = true;
                if (!_silentRefresh)
                {
                    _statusLabel.Text = "Sincronizando biblioteca do Spotify...";
                    _statusLabel.ForeColor = Color.FromArgb(107, 191, 142);
                }
                _webView.CoreWebView2.Navigate("https://open.spotify.com/collection/tracks");
                return;
            }

            if (!hasLikedHash && _validationAttempts < 7)
            {
                _validationAttempts++;
                return;
            }

            string? displayName = null;
            try
            {
                var domNameJson = await _webView.CoreWebView2.ExecuteScriptAsync(
                    "(function(){ var el = document.querySelector('[data-testid=\"user-widget-link\"]') || document.querySelector('button[data-testid=\"user-widget-link\"]'); return el ? (el.getAttribute('aria-label') || el.getAttribute('title') || '') : ''; })()");
                var domName = JsonSerializer.Deserialize<string>(domNameJson);
                if (!string.IsNullOrWhiteSpace(domName))
                    displayName = domName.Trim();
            }
            catch { }

            Dictionary<string, string> hashesCopy;
            Dictionary<string, string> varsCopy;
            lock (_capturedHashes)
            {
                hashesCopy = new Dictionary<string, string>(_capturedHashes, StringComparer.OrdinalIgnoreCase);
                varsCopy = new Dictionary<string, string>(_capturedVariables, StringComparer.OrdinalIgnoreCase);
            }

            var session = new SpotifyAuthSession
            {
                IsWebSession = true,
                AccessToken = token,
                ClientToken = clientToken,
                SpDcCookie = spDc,
                UserAgent = ua,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(55),
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Spotify" : displayName,
                OperationHashes = hashesCopy,
                OperationVariables = varsCopy
            };

            var store = new LocalSpotifySessionStore();
            store.Save(session);

            SignedInSuccessfully = true;
            _pollTimer.Stop();
            _silentTimeoutTimer?.Stop();
            Close();
        }
        catch
        {
            // Retry on next poll
        }
        finally
        {
            _finalizing = false;
        }
    }

    private void OnFormClosedCleanup(object? sender, FormClosedEventArgs e)
    {
        _pollTimer.Stop();
        _pollTimer.Dispose();
        _silentTimeoutTimer?.Stop();
        _silentTimeoutTimer?.Dispose();
        _webView.Dispose();
    }
}

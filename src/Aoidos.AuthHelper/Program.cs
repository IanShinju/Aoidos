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

        if (args.Any(a => a.Equals("--youtube-refresh", StringComparison.OrdinalIgnoreCase)))
        {
            using var form = new YouTubeSignInForm(silentRefresh: true);
            Application.Run(form);
            return form.SignedInSuccessfully ? 0 : 1;
        }

        if (args.Any(a => a.Equals("--spotify", StringComparison.OrdinalIgnoreCase)))
        {
            using var form = new SpotifySignInForm();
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
    private const string MusicHomeUrl = "https://music.youtube.com/";

    private readonly bool _silentRefresh;
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _cookiePollTimer;
    private readonly System.Windows.Forms.Timer? _silentTimeoutTimer;
    private bool _capturing;
    private bool _triedPassiveLoginFallback;
    private int _failedSilentChecks;

    public bool SignedInSuccessfully { get; private set; }

    public YouTubeSignInForm(bool silentRefresh = false)
    {
        _silentRefresh = silentRefresh;
        Text = "Aoidos — Entrar com Google";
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
            Width = 500;
            Height = 660;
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
            Text = "Entre com sua conta Google — esta janela fecha automaticamente.",
            ForeColor = Color.FromArgb(156, 165, 179),
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleLeft
        };

        header.Controls.Add(_statusLabel);
        Controls.Add(_webView);
        Controls.Add(header);

        _cookiePollTimer = new System.Windows.Forms.Timer { Interval = 900 };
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

            _webView.CoreWebView2.Navigate(_silentRefresh ? MusicHomeUrl : LoginUrl);
            _cookiePollTimer.Start();
            _silentTimeoutTimer?.Start();
        }
        catch (Exception ex)
        {
            if (!_silentRefresh)
            {
                MessageBox.Show(
                    $"Não foi possível abrir o login do Windows (WebView2).\n\nDetalhes: {ex.Message}",
                    "Aoidos — Login",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            Close();
        }
    }

    private async Task TryCaptureSessionAsync()
    {
        if (_capturing || SignedInSuccessfully || _webView.CoreWebView2 is null)
            return;

        var currentUrl = _webView.CoreWebView2.Source ?? string.Empty;
        if (!currentUrl.StartsWith("https://music.youtube.com", StringComparison.OrdinalIgnoreCase))
        {
            // During silent refresh, if Google redirected us to an interactive sign-in screen, bail out cleanly
            if (_silentRefresh &&
                _triedPassiveLoginFallback &&
                currentUrl.Contains("accounts.google.com/v3/signin", StringComparison.OrdinalIgnoreCase))
            {
                Close();
            }
            return;
        }

        _capturing = true;
        try
        {
            var cookies = await _webView.CoreWebView2.CookieManager.GetCookiesAsync("https://music.youtube.com");
            var cookieMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cookies)
            {
                if (!string.IsNullOrEmpty(c.Name) && !string.IsNullOrEmpty(c.Value))
                    cookieMap[c.Name] = c.Value;
            }

            var hasAuthCookie = cookieMap.ContainsKey("SAPISID") || cookieMap.ContainsKey("__Secure-3PAPISID");
            if (!hasAuthCookie)
            {
                if (_silentRefresh && !_triedPassiveLoginFallback && ++_failedSilentChecks >= 3)
                {
                    _triedPassiveLoginFallback = true;
                    _webView.CoreWebView2.Navigate(LoginUrl);
                }
                return;
            }

            var ua = _webView.CoreWebView2.Settings.UserAgent;
            if (string.IsNullOrWhiteSpace(ua))
                ua = YouTubeAuthSession.DefaultUserAgent;

            var cookieHeader = string.Join("; ", cookieMap.Select(kv => $"{kv.Key}={kv.Value}"));
            var session = new YouTubeAuthSession
            {
                CookieHeader = cookieHeader,
                UserAgent = ua,
                SavedAt = DateTimeOffset.UtcNow
            };

            if (!session.IsValid)
                return;

            if (!_silentRefresh)
            {
                _statusLabel.Text = "Validando sessão...";
                _statusLabel.ForeColor = Color.FromArgb(127, 168, 155);
            }

            var store = new LocalSessionStore();
            using var verifier = new YtMusicInnerTubeClient(session, store);
            var verify = await verifier.VerifyAndConnectAsync(session);
            if (!verify.Success)
            {
                // Google's background RotateCookies may need a passive ServiceLogin roundtrip to renew PSIDTS
                if (_silentRefresh && !_triedPassiveLoginFallback && ++_failedSilentChecks >= 3)
                {
                    _triedPassiveLoginFallback = true;
                    _webView.CoreWebView2.Navigate(LoginUrl);
                }
                return;
            }

            store.Save(session);

            SignedInSuccessfully = true;
            _cookiePollTimer.Stop();
            _silentTimeoutTimer?.Stop();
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
        _silentTimeoutTimer?.Stop();
        _silentTimeoutTimer?.Dispose();
        _webView.Dispose();
    }
}

/// <summary>
/// 1-click disposable Spotify Sign-In helper (zero Developer Dashboard, zero Client ID).
/// Opens accounts.spotify.com -> open.spotify.com, captures what the app needs to read the library
/// and closes by itself. The same window, already signed in, updates the library later on.
/// </summary>
internal sealed class SpotifySignInForm : Form
{
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly SpotifyWebCapture _capture = new();
    private bool _finalizing;

    public bool SignedInSuccessfully { get; private set; }

    public SpotifySignInForm()
    {
        Text = "Aoidos — Entrar no Spotify";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Color.FromArgb(12, 14, 17);
        ForeColor = Color.FromArgb(228, 231, 236);

        Width = 520;
        Height = 680;
        StartPosition = FormStartPosition.CenterScreen;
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

            core.Navigate(SpotifyWebCapture.LoginUrl);
            _pollTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Não foi possível abrir o login do Spotify (WebView2).\n\nDetalhes: {ex.Message}",
                "Aoidos — Spotify",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            Close();
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            string? Header(string name) => e.Request.Headers.Contains(name) ? e.Request.Headers.GetHeader(name) : null;

            string? body = null;
            if (e.Request.Content is { } content && e.Request.Uri.Contains("/pathfinder/", StringComparison.OrdinalIgnoreCase))
            {
                using var copy = new MemoryStream();
                content.CopyTo(copy);
                if (content.CanSeek)
                    content.Position = 0;
                body = System.Text.Encoding.UTF8.GetString(copy.ToArray());
            }

            _capture.Observe(e.Request.Uri, Header("Authorization"), Header("client-token"), body);
        }
        catch { }
    }

    private async Task TryFinalizeCaptureAsync()
    {
        if (_finalizing || SignedInSuccessfully || _webView.CoreWebView2 is not { } core)
            return;

        if (core.Source?.StartsWith(SpotifyWebCapture.HomeUrl, StringComparison.OrdinalIgnoreCase) != true)
            return;

        _finalizing = true;
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(SpotifyWebCapture.HomeUrl);
            if (cookies.All(c => c.Name != SpotifyWebCapture.SessionCookieName || string.IsNullOrWhiteSpace(c.Value)))
                return; // Still anonymous / not signed in yet

            switch (_capture.Check())
            {
                case SpotifyWebCapture.NextStep.Reload:
                    core.Reload();
                    return;

                case SpotifyWebCapture.NextStep.OpenLikedSongs:
                    _statusLabel.Text = "Sincronizando biblioteca do Spotify...";
                    _statusLabel.ForeColor = Color.FromArgb(107, 191, 142);
                    core.Navigate(SpotifyWebCapture.LikedSongsUrl);
                    return;

                case SpotifyWebCapture.NextStep.Wait:
                    return;
            }

            var displayName = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(SpotifyWebCapture.DisplayNameScript));
            new LocalSpotifySessionStore().Save(_capture.CreateSession(displayName, core.Settings.UserAgent));

            SignedInSuccessfully = true;
            _pollTimer.Stop();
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
        _webView.Dispose();
    }
}

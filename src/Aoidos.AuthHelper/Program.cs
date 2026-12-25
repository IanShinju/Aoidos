using Aoidos.Core.YouTube;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Aoidos.AuthHelper;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        ApplicationConfiguration.Initialize();
        using var form = new YouTubeSignInForm();
        Application.Run(form);
        return form.SignedInSuccessfully ? 0 : 1;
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

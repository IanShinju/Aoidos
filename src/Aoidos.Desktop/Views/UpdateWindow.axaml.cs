using Aoidos.Core.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aoidos.Desktop.Views;

public partial class UpdateWindow : Window
{
    private readonly AppUpdateService _updateService;
    private readonly Action<string>? _onDismissVersion;
    private UpdateReleaseInfo? _release;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public UpdateWindow()
    {
        InitializeComponent();
        _updateService = new AppUpdateService();
        WireEvents();
    }

    public UpdateWindow(
        AppUpdateService updateService,
        UpdateReleaseInfo? preloadedRelease = null,
        Action<string>? onDismissVersion = null)
    {
        InitializeComponent();
        _updateService = updateService;
        _release = preloadedRelease;
        _onDismissVersion = onDismissVersion;
        WireEvents();
    }

    private void WireEvents()
    {
        HeaderDragRegion.PointerPressed += OnHeaderPointerPressed;
        KeyDown += OnWindowKeyDown;
        Opened += OnWindowOpenedAsync;
        Closed += (_, _) =>
        {
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
        };
    }

    private async void OnWindowOpenedAsync(object? sender, EventArgs e)
    {
        if (_release is null)
        {
            VersionTransitionText.Text = AppUpdateService.CurrentVersionLabel;
            _release = await _updateService.CheckForUpdatesAsync();
        }

        RenderReleaseInfo(_release);
    }

    private void RenderReleaseInfo(UpdateReleaseInfo? info)
    {
        if (info is null)
        {
            ReleaseTitleText.Text = "Não foi possível verificar agora";
            VersionTransitionText.Text = AppUpdateService.CurrentVersionLabel;
            ReleaseDateText.Text = string.Empty;
            ReleaseNotesText.Text = "Sem conexão com o GitHub no momento. Você pode tentar novamente mais tarde.";
            UpdateNowButton.IsVisible = false;
            LaterButton.Content = "Fechar";
            return;
        }

        if (info.IsUpdateAvailable)
        {
            HeaderTitleText.Text = "Nova atualização disponível";
            ReleaseTitleText.Text = info.Title;
            VersionTransitionText.Text = $"{AppUpdateService.CurrentVersionLabel}  →  {info.TagName}";
            UpdateNowButton.IsVisible = true;
            LaterButton.Content = "Agora não";
            FooterHintText.Text = "Atualização opcional · nada é forçado.";
        }
        else
        {
            HeaderTitleText.Text = "Aoidos atualizado";
            ReleaseTitleText.Text = "Você já está na versão mais recente";
            VersionTransitionText.Text = AppUpdateService.CurrentVersionLabel;
            UpdateNowButton.IsVisible = false;
            LaterButton.Content = "Fechar";
            FooterHintText.Text = "Últimas novidades desta versão:";
        }

        ReleaseDateText.Text = info.PublishedAt.HasValue
            ? $"Publicada em {info.PublishedAt.Value.ToLocalTime():dd/MM/yyyy}"
            : string.Empty;
        ReleaseNotesText.Text = info.ReleaseNotes;
    }

    private async void OnUpdateNowClick(object? sender, RoutedEventArgs e)
    {
        if (_release is null || _isDownloading)
            return;

        // If no .exe Setup asset is attached (e.g. Linux/macOS or older release), open GitHub Releases cleanly
        if (string.IsNullOrWhiteSpace(_release.InstallerDownloadUrl))
        {
            AppUpdateService.OpenReleasePage(_release.HtmlUrl);
            Close();
            return;
        }

        _isDownloading = true;
        UpdateNowButton.IsEnabled = false;
        LaterButton.Content = "Cancelar";
        DownloadProgressPanel.IsVisible = true;
        DownloadStatusText.Text = $"Baixando {_release.InstallerFileName ?? "instalador"}...";
        DownloadProgressBar.Value = 0;
        DownloadPercentText.Text = "0%";

        _downloadCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<double>(pct =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    DownloadProgressBar.Value = pct;
                    DownloadPercentText.Text = $"{pct:F0}%";
                });
            });

            var installerPath = await _updateService.DownloadInstallerAsync(_release, progress, _downloadCts.Token);
            if (string.IsNullOrWhiteSpace(installerPath))
            {
                AppUpdateService.OpenReleasePage(_release.HtmlUrl);
                Close();
                return;
            }

            DownloadStatusText.Text = "Abrindo instalador...";
            AppUpdateService.LaunchInstaller(installerPath);

            if (Application.Current is App app)
                app.RequestShutdown();
            else
                Close();
        }
        catch (OperationCanceledException)
        {
            DownloadProgressPanel.IsVisible = false;
            UpdateNowButton.IsEnabled = true;
            LaterButton.Content = "Agora não";
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = $"Falha no download: {ex.Message}";
            UpdateNowButton.IsEnabled = true;
            LaterButton.Content = "Fechar";
        }
        finally
        {
            _isDownloading = false;
        }
    }

    private void OnLaterClick(object? sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        if (_release is { IsUpdateAvailable: true })
            _onDismissVersion?.Invoke(_release.TagName);

        Close();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
            BeginMoveDrag(e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            OnLaterClick(sender, e);
            e.Handled = true;
        }
    }
}

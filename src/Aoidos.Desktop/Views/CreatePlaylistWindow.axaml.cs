using Aoidos.Core.Models;
using Aoidos.Desktop.Platform;
using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Aoidos.Desktop.Views;

public partial class CreatePlaylistWindow : Window
{
    public Playlist? CreatedPlaylist { get; private set; }

    public CreatePlaylistWindow()
    {
        InitializeComponent();

        HeaderDragRegion.PointerPressed += OnHeaderPointerPressed;
        PhotoDropZone.PointerPressed += OnPhotoZoneClick;
        PhotoDropZone.AddHandler(DragDrop.DragOverEvent, OnPhotoDragOver);
        PhotoDropZone.AddHandler(DragDrop.DropEvent, OnPhotoDrop);
        TrackSearchBox.KeyDown += OnTrackSearchKeyDown;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += OnWindowOpenedAsync;
    }

    private async void OnWindowOpenedAsync(object? sender, EventArgs e)
    {
        if (DataContext is CreatePlaylistViewModel vm)
        {
            vm.PlaylistCreated += OnPlaylistCreated;
            await vm.InitializeAsync();
        }
        NameTextBox.Focus();
    }

    private void OnPlaylistCreated(Playlist playlist)
    {
        CreatedPlaylist = playlist;
        Close(playlist);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
            BeginMoveDrag(e);
    }

    private async void OnPhotoZoneClick(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || StorageProvider is null)
            return;

        if (DataContext is not CreatePlaylistViewModel vm)
            return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Escolher foto de capa da playlist",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Imagens (PNG, JPG, WebP, BMP)")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"],
                    MimeTypes = ["image/png", "image/jpeg", "image/webp", "image/bmp"]
                }
            ]
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
            return;

        var imported = ClipboardImageHelper.TryImportPhotoFile(path);
        if (imported is { } ok)
            vm.SetCoverImage(ok.Preview, ok.SavedPath);
        else
            vm.ShowInvalidPhotoMessage();
    }

    private void OnPhotoDragOver(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        var hasValidPhoto = files is not null &&
                            files.Any(f =>
                            {
                                var p = f.TryGetLocalPath();
                                return p is not null && ClipboardImageHelper.IsAllowedPhotoFile(p);
                            });

        e.DragEffects = hasValidPhoto ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPhotoDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not CreatePlaylistViewModel vm)
            return;

        var files = e.Data.GetFiles();
        if (files is null)
            return;

        foreach (var f in files)
        {
            var path = f.TryGetLocalPath();
            if (path is null)
                continue;

            var imported = ClipboardImageHelper.TryImportPhotoFile(path);
            if (imported is { } ok)
            {
                vm.SetCoverImage(ok.Preview, ok.SavedPath);
                e.Handled = true;
                return;
            }
        }

        vm.ShowInvalidPhotoMessage();
        e.Handled = true;
    }

    private async void OnPastePhotoClick(object? sender, RoutedEventArgs e)
    {
        await TryPastePhotoAsync(showErrorIfNotImage: true);
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
            return;
        }

        // Ctrl+V: if clipboard holds an image or image file, paste directly as playlist cover!
        // If user is typing inside a TextBox and clipboard only has plain text, let normal text paste run untouched.
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var isTextBoxFocused = FocusManager?.GetFocusedElement() is TextBox;
            var pastedImage = await TryPastePhotoAsync(showErrorIfNotImage: !isTextBoxFocused);
            if (pastedImage)
                e.Handled = true;
        }
    }

    private async Task<bool> TryPastePhotoAsync(bool showErrorIfNotImage)
    {
        if (DataContext is not CreatePlaylistViewModel vm)
            return false;

        var res = await ClipboardImageHelper.TryReadPhotoFromClipboardAsync(Clipboard);
        if (res is { } ok)
        {
            vm.SetCoverImage(ok.Preview, ok.SavedPath);
            return true;
        }

        if (showErrorIfNotImage)
            vm.ShowInvalidPhotoMessage();

        return false;
    }

    private void OnTrackSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is CreatePlaylistViewModel vm)
        {
            vm.SearchTracksCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}

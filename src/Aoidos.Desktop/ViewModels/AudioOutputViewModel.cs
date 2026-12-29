using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Aoidos.Desktop.ViewModels;

/// <param name="Id">Null follows the system's default device.</param>
public sealed record AudioOutputOption(string? Id, string Name);

/// <summary>The "Saída de áudio" setting: shows where the sound is going and lets the user change it.</summary>
public sealed partial class AudioOutputViewModel : ViewModelBase
{
    private readonly IAudioEngine _engine;
    private readonly UserPreferences _preferences;
    private readonly LocalPreferencesStore _store;
    private bool _isRefreshing;

    [ObservableProperty]
    private IReadOnlyList<AudioOutputOption> _options = [];

    [ObservableProperty]
    private AudioOutputOption? _selected;

    public AudioOutputViewModel(IAudioEngine engine, UserPreferences preferences, LocalPreferencesStore store)
    {
        _engine = engine;
        _preferences = preferences;
        _store = store;
        _ = engine.SetOutputDeviceAsync(preferences.AudioOutputId);
    }

    /// <summary>Devices come and go, so this runs each time the settings open.</summary>
    public async Task RefreshAsync()
    {
        IReadOnlyList<AudioOutputDevice> devices;
        try
        {
            devices = await Task.Run(_engine.GetOutputDevices);
        }
        catch (Exception)
        {
            devices = [];
        }

        var systemDefault = devices.FirstOrDefault(d => d.IsDefault);
        List<AudioOutputOption> options =
        [
            new(null, systemDefault is null ? "Padrão do sistema" : $"Padrão · {systemDefault.Name}"),
            .. devices.Select(d => new AudioOutputOption(d.Id, d.Name))
        ];

        var selected = options.Find(o => o.Id == _preferences.AudioOutputId);
        if (selected is null)
        {
            // Kept, so the sound returns to it once it is connected again
            selected = new AudioOutputOption(_preferences.AudioOutputId, $"{_preferences.AudioOutputName} (desconectada)");
            options.Add(selected);
        }

        _isRefreshing = true;
        Options = options;
        Selected = selected;
        _isRefreshing = false;
    }

    partial void OnSelectedChanged(AudioOutputOption? value)
    {
        if (_isRefreshing || value is null || value.Id == _preferences.AudioOutputId)
            return;

        _preferences.AudioOutputId = value.Id;
        _preferences.AudioOutputName = value.Id is null ? null : value.Name;
        _store.Save(_preferences);
        _ = _engine.SetOutputDeviceAsync(value.Id);
    }
}

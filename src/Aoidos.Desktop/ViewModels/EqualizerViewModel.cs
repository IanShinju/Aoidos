using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class EqualizerViewModel : ViewModelBase
{
    private readonly IAudioEngine _engine;
    private readonly UserPreferences _prefs;
    private readonly LocalPreferencesStore _prefsStore;
    private bool _suppressUpdates;

    public EqualizerViewModel(IAudioEngine engine, UserPreferences prefs, LocalPreferencesStore prefsStore)
    {
        _engine = engine;
        _prefs = prefs;
        _prefsStore = prefsStore;

        _suppressUpdates = true;
        IsEnabled = prefs.Equalizer.IsEnabled;
        NormalizeVolume = prefs.Equalizer.NormalizeVolume;
        ActivePreset = prefs.Equalizer.PresetName;
        Band0 = prefs.Equalizer.BandGainsDb[0];
        Band1 = prefs.Equalizer.BandGainsDb[1];
        Band2 = prefs.Equalizer.BandGainsDb[2];
        Band3 = prefs.Equalizer.BandGainsDb[3];
        Band4 = prefs.Equalizer.BandGainsDb[4];
        _suppressUpdates = false;

        _engine.ApplyEqualizer(prefs.Equalizer);
    }

    public IReadOnlyList<string> PresetNames { get; } = EqualizerSettings.Presets.Keys.ToList();

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _normalizeVolume = true;

    [ObservableProperty]
    private string _activePreset = "Flat";

    [ObservableProperty]
    private double _band0;

    [ObservableProperty]
    private double _band1;

    [ObservableProperty]
    private double _band2;

    [ObservableProperty]
    private double _band3;

    [ObservableProperty]
    private double _band4;

    public string Band0Label => FormatDb(Band0);
    public string Band1Label => FormatDb(Band1);
    public string Band2Label => FormatDb(Band2);
    public string Band3Label => FormatDb(Band3);
    public string Band4Label => FormatDb(Band4);

    partial void OnIsEnabledChanged(bool value) => CommitChanges();
    partial void OnNormalizeVolumeChanged(bool value) => CommitChanges();

    partial void OnBand0Changed(double value) { OnPropertyChanged(nameof(Band0Label)); MarkCustomAndCommit(); }
    partial void OnBand1Changed(double value) { OnPropertyChanged(nameof(Band1Label)); MarkCustomAndCommit(); }
    partial void OnBand2Changed(double value) { OnPropertyChanged(nameof(Band2Label)); MarkCustomAndCommit(); }
    partial void OnBand3Changed(double value) { OnPropertyChanged(nameof(Band3Label)); MarkCustomAndCommit(); }
    partial void OnBand4Changed(double value) { OnPropertyChanged(nameof(Band4Label)); MarkCustomAndCommit(); }

    [RelayCommand]
    private void ApplyPreset(string presetName)
    {
        if (!EqualizerSettings.Presets.TryGetValue(presetName, out var gains))
            return;

        _suppressUpdates = true;
        IsEnabled = presetName != "Flat";
        ActivePreset = presetName;
        Band0 = gains[0];
        Band1 = gains[1];
        Band2 = gains[2];
        Band3 = gains[3];
        Band4 = gains[4];
        _suppressUpdates = false;

        OnPropertyChanged(nameof(Band0Label));
        OnPropertyChanged(nameof(Band1Label));
        OnPropertyChanged(nameof(Band2Label));
        OnPropertyChanged(nameof(Band3Label));
        OnPropertyChanged(nameof(Band4Label));

        CommitChanges();
    }

    private void MarkCustomAndCommit()
    {
        if (_suppressUpdates)
            return;

        ActivePreset = "Personalizado";
        if (!IsEnabled)
        {
            _suppressUpdates = true;
            IsEnabled = true;
            _suppressUpdates = false;
        }
        CommitChanges();
    }

    private void CommitChanges()
    {
        if (_suppressUpdates)
            return;

        _prefs.Equalizer.IsEnabled = IsEnabled;
        _prefs.Equalizer.NormalizeVolume = NormalizeVolume;
        _prefs.Equalizer.PresetName = ActivePreset;
        _prefs.Equalizer.BandGainsDb = [(float)Band0, (float)Band1, (float)Band2, (float)Band3, (float)Band4];

        _engine.ApplyEqualizer(_prefs.Equalizer);
        _prefsStore.Save(_prefs);
    }

    private static string FormatDb(double db) => db >= 0 ? $"+{db:0.0}" : $"{db:0.0}";
}

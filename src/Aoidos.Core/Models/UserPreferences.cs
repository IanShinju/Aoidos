using System.Text.Json;

namespace Aoidos.Core.Models;

public sealed class EqualizerSettings
{
    public bool IsEnabled { get; set; }
    public bool NormalizeVolume { get; set; } = true;
    public string PresetName { get; set; } = "Flat";

    // 5 bands: 60Hz, 230Hz, 910Hz, 3.6kHz, 14kHz (-12 dB to +12 dB)
    public float[] BandGainsDb { get; set; } = [0f, 0f, 0f, 0f, 0f];

    public static readonly float[] Frequencies = [60f, 230f, 910f, 3600f, 14000f];
    public static readonly string[] BandLabels = ["60Hz", "230Hz", "910Hz", "3.6k", "14k"];

    public static readonly IReadOnlyDictionary<string, float[]> Presets = new Dictionary<string, float[]>
    {
        ["Flat"] = [0f, 0f, 0f, 0f, 0f],
        ["Bass"] = [5.5f, 3.0f, 0f, 0.5f, 1.0f],
        ["Vocal"] = [-1.5f, 0.5f, 3.5f, 3.0f, 1.0f],
        ["Acústico"] = [2.0f, 1.0f, 1.5f, 2.5f, 2.0f],
        ["Noturno"] = [2.5f, 0.5f, -1.0f, -1.5f, -2.5f]
    };
}

/// <summary>
/// Persisted user preferences stored locally in %LocalAppData%\Aoidos\preferences.json.
/// </summary>
public sealed class UserPreferences
{
    public bool PreferStaticAlbumArt { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoplayRadio { get; set; } = true;
    public bool SavePlayHistory { get; set; } = true;
    public bool AutoFlow { get; set; } = true;
    public string? AudioOutputId { get; set; } // null follows the system default
    public string? AudioOutputName { get; set; }
    public bool EnableDiscordRpc { get; set; } = true;
    public string DiscordApplicationId { get; set; } = string.Empty;
    public string DismissedUpdateVersion { get; set; } = string.Empty;
    public bool HasCompletedOnboarding { get; set; }
    public string ActiveSourceId { get; set; } = "unified";
    public string SpotifyClientId { get; set; } = string.Empty;
    public List<string> LocalMusicFolders { get; set; } = [];
    public List<string> PlaylistOrder { get; set; } = [];
    public EqualizerSettings Equalizer { get; set; } = new();
}

public sealed class LocalPreferencesStore
{
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public LocalPreferencesStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "preferences.json");
    }

    public UserPreferences Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var prefs = JsonSerializer.Deserialize<UserPreferences>(json);
                if (prefs is not null)
                {
                    if (prefs.Equalizer.BandGainsDb is not { Length: 5 })
                        prefs.Equalizer.BandGainsDb = [0f, 0f, 0f, 0f, 0f];
                    return prefs;
                }
            }
        }
        catch { }

        return new UserPreferences();
    }

    public void Save(UserPreferences prefs)
    {
        try
        {
            var json = JsonSerializer.Serialize(prefs, JsonOpts);
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }
}

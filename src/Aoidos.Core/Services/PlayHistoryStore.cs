using System.Text.Json;
using System.Text.Json.Serialization;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;

namespace Aoidos.Core.Services;

public enum DayPeriod
{
    Morning,
    Afternoon,
    Night
}

/// <summary>
/// What the user really listened to, from every source, kept only on this PC in %LocalAppData%\Aoidos\play-history.json.
/// The same song on Spotify and YouTube Music counts as one.
/// </summary>
public sealed class PlayHistoryStore
{
    private const int MaxTracks = 1000;
    private static readonly TimeSpan ForgottenAfter = TimeSpan.FromDays(14);
    private static readonly JsonSerializerOptions JsonOpts = new() { IgnoreReadOnlyProperties = true };

    private readonly string _filePath;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private HistoryFile? _history;

    public PlayHistoryStore(string? directory = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        directory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, "play-history.json");
    }

    /// <summary>Changes whenever something is recorded or erased, so pages know when to refresh.</summary>
    public int Version { get; private set; }

    public int Count
    {
        get { lock (_lock) return LoadLocked().Tracks.Count; }
    }

    public DayPeriod CurrentPeriod => _time.GetLocalNow().Hour switch
    {
        >= 5 and < 12 => DayPeriod.Morning,
        >= 12 and < 18 => DayPeriod.Afternoon,
        _ => DayPeriod.Night
    };

    /// <param name="duration">Length reported by the player, for songs whose service did not send one.</param>
    public void Record(Track track, TimeSpan duration = default)
    {
        lock (_lock)
        {
            var history = LoadLocked();
            history.StartedAt ??= _time.GetUtcNow();

            var key = MusicProviderRouter.BuildTrackDedupeKey(track);
            if (!history.Tracks.TryGetValue(key, out var entry))
                history.Tracks[key] = entry = new HistoryEntry { Track = Copy(track, 0, duration) };

            entry.Plays++;
            entry.LastPlayed = _time.GetUtcNow();
            entry.PlaysByPeriod[(int)CurrentPeriod]++;

            if (history.Tracks.Count > MaxTracks)
                history.Tracks.Remove(LeastValuable(history));

            Version++;
            SaveLocked(history);
        }
    }

    public IReadOnlyList<Track> MostPlayed(int max, int minPlays = 1) => Select(entries => entries
        .Where(e => e.Plays >= minPlays)
        .OrderByDescending(e => e.Plays)
        .ThenByDescending(e => e.LastPlayed)
        .Take(max));

    public IReadOnlyList<Track> Recent(int max) => Select(entries => entries
        .OrderByDescending(e => e.LastPlayed)
        .Take(max));

    /// <summary>What usually plays at this time of day. Songs heard mostly in this period come before all-day ones.</summary>
    public IReadOnlyList<Track> ForPeriod(DayPeriod period, int max) => Select(entries => entries
        .Where(e => e.PlaysByPeriod[(int)period] > 0)
        .OrderByDescending(e => e.PlaysByPeriod[(int)period] * (double)e.PlaysByPeriod[(int)period] / e.Plays)
        .ThenByDescending(e => e.LastPlayed)
        .Take(max));

    /// <summary>Favorites that have not been heard for a while. Empty until there are two weeks of history to compare with.</summary>
    public IReadOnlyList<Track> Forgotten(IReadOnlyList<Track> liked, int max)
    {
        lock (_lock)
        {
            var history = LoadLocked();
            var limit = _time.GetUtcNow() - ForgottenAfter;
            if (history.StartedAt is null || history.StartedAt > limit)
                return [];

            var likedKeys = liked.Select(MusicProviderRouter.BuildTrackDedupeKey).ToHashSet();
            var oncePlayedOften = history.Tracks
                .Where(e => e.Value.LastPlayed < limit && (e.Value.Plays >= 3 || likedKeys.Contains(e.Key)))
                .OrderByDescending(e => e.Value.Plays)
                .Select(e => Copy(e.Value.Track, e.Value.Plays));

            // The liked list has the newest first; the oldest ones are the most likely to be forgotten
            var likedButNeverPlayed = liked
                .Reverse()
                .Where(t => !history.Tracks.ContainsKey(MusicProviderRouter.BuildTrackDedupeKey(t)));

            return oncePlayedOften.Concat(likedButNeverPlayed).Take(max).ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _history = new HistoryFile();
            Version++;
            try
            {
                File.Delete(_filePath);
            }
            catch
            {
                // In use by another program: overwrite it with the empty history instead
                SaveLocked(_history);
            }
        }
    }

    private IReadOnlyList<Track> Select(Func<IEnumerable<HistoryEntry>, IEnumerable<HistoryEntry>> query)
    {
        lock (_lock)
            return query(LoadLocked().Tracks.Values).Select(e => Copy(e.Track, e.Plays)).ToList();
    }

    private static string LeastValuable(HistoryFile history) => history.Tracks
        .OrderBy(e => e.Value.Plays >= 3)
        .ThenBy(e => e.Value.LastPlayed)
        .First().Key;

    private HistoryFile LoadLocked()
    {
        if (_history is not null)
            return _history;

        try
        {
            if (File.Exists(_filePath))
            {
                using var stream = File.OpenRead(_filePath);
                _history = JsonSerializer.Deserialize<HistoryFile>(stream, JsonOpts);
            }
        }
        catch (JsonException)
        {
            // Damaged file: start again rather than stop the player
        }
        catch (Exception)
        {
            // Busy for a moment (backup, antivirus): try again next time and never write over it
            return new HistoryFile { IsTemporary = true };
        }

        return _history ??= new HistoryFile();
    }

    private void SaveLocked(HistoryFile history)
    {
        if (history.IsTemporary)
            return;

        try
        {
            // Write aside and swap, so closing the app mid-write never loses the history
            var temp = _filePath + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, history, JsonOpts);
            File.Move(temp, _filePath, overwrite: true);
        }
        catch { }
    }

    // Callers change IsLiked and PlayCount on the tracks they show, so everyone gets their own copy
    private static Track Copy(Track t, int plays, TimeSpan knownDuration = default) => new()
    {
        Id = t.Id,
        Title = t.Title,
        Artist = t.Artist,
        Album = t.Album,
        Duration = t.Duration > TimeSpan.Zero ? t.Duration : knownDuration,
        PlayCount = plays,
        IsLiked = t.IsLiked,
        MoodTag = t.MoodTag,
        ArtworkUrl = t.ArtworkUrl,
        LocalFilePath = t.LocalFilePath,
        DirectStreamUrl = t.DirectStreamUrl,
        SourceId = t.SourceId,
        AccentHex = t.AccentHex,
        CoverStartHex = t.CoverStartHex,
        CoverEndHex = t.CoverEndHex,
        Monogram = t.Monogram,
        QualityLabel = t.QualityLabel
    };

    private sealed class HistoryFile
    {
        [JsonIgnore]
        public bool IsTemporary { get; init; }
        public DateTimeOffset? StartedAt { get; set; }
        public Dictionary<string, HistoryEntry> Tracks { get; set; } = [];
    }

    private sealed class HistoryEntry
    {
        public required Track Track { get; init; }
        public int Plays { get; set; }
        public DateTimeOffset LastPlayed { get; set; }
        public int[] PlaysByPeriod { get; set; } = new int[3];
    }
}

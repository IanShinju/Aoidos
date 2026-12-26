using System.Text.Json;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>The playlists made by Aoidos and the day each group was made.</summary>
public sealed record GeneratedPlaylists
{
    public DateOnly MixesDay { get; init; }
    public DateOnly DiscoveriesWeek { get; init; }
    public DateOnly BecauseDay { get; init; }
    public IReadOnlyList<Playlist> Mixes { get; init; } = [];
    public Playlist? Discoveries { get; init; }
    public Playlist? Because { get; init; }

    public IEnumerable<Playlist> All() => Mixes.Append(Discoveries).Append(Because).OfType<Playlist>();
}

/// <summary>
/// Keeps the generated playlists in %LocalAppData%\Aoidos\generated-playlists.json, so they are made
/// once a day (or week) and are already there when the app opens.
/// </summary>
public sealed class GeneratedPlaylistStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { IgnoreReadOnlyProperties = true };
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);

    private readonly string _filePath;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _lock = new();
    private GeneratedPlaylists? _current;
    private DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;
    private int _generation;

    public GeneratedPlaylistStore(string? directory = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        directory ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoidos");
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, "generated-playlists.json");
    }

    public GeneratedPlaylists Current
    {
        get { lock (_lock) return _current ??= Load(); }
    }

    /// <summary>
    /// Makes whatever is out of date, and returns whether anything changed. Cheap to call often:
    /// it does nothing while today's playlists are in place or shortly after a failed attempt.
    /// </summary>
    public async Task<bool> RefreshAsync(
        Func<CancellationToken, Task<KnownMusic>> getKnownMusic,
        Func<Track, CancellationToken, Task<IReadOnlyList<Track>>> getRadio,
        CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var isUpToDate = Current.MixesDay == today && Current.DiscoveriesWeek == weekStart && Current.BecauseDay == today;
        if (isUpToDate || !await _refreshGate.WaitAsync(0, ct).ConfigureAwait(false))
            return false;

        try
        {
            int generation;
            lock (_lock)
            {
                if (_time.GetUtcNow() - _lastAttempt < RetryAfter)
                    return false;

                _lastAttempt = _time.GetUtcNow();
                generation = _generation;
            }

            var generator = new PlaylistGenerator(await getKnownMusic(ct).ConfigureAwait(false), getRadio);
            var changed = false;

            // Saved after each group, so closing the app halfway does not waste the requests already made
            if (Current.MixesDay != today && await generator.CreateMixesAsync(today, ct).ConfigureAwait(false) is { Count: > 0 } mixes)
                changed |= Update(generation, c => c with { Mixes = mixes, MixesDay = today });

            if (Current.DiscoveriesWeek != weekStart && await generator.CreateDiscoveriesAsync(weekStart, ct).ConfigureAwait(false) is { } discoveries)
                changed |= Update(generation, c => c with { Discoveries = discoveries, DiscoveriesWeek = weekStart });

            if (Current.BecauseDay != today && await generator.CreateBecauseYouPlayedAsync(today, ct).ConfigureAwait(false) is { } because)
                changed |= Update(generation, c => c with { Because = because, BecauseDay = today });

            return changed;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>Forgets everything. Call it when an account changes or the history is erased.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _current = new GeneratedPlaylists();
            _lastAttempt = DateTimeOffset.MinValue;
            _generation++;
            try
            {
                File.Delete(_filePath);
            }
            catch { }
        }
    }

    // A refresh that was already running when Clear was called must not bring the old playlists back
    private bool Update(int generation, Func<GeneratedPlaylists, GeneratedPlaylists> change)
    {
        lock (_lock)
        {
            if (generation != _generation)
                return false;

            _current = change(Current);
            Save(_current);
            return true;
        }
    }

    private GeneratedPlaylists Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                using var stream = File.OpenRead(_filePath);
                return JsonSerializer.Deserialize<GeneratedPlaylists>(stream, JsonOpts) ?? new GeneratedPlaylists();
            }
        }
        catch
        {
            // Unreadable file: the next refresh writes a new one
        }

        return new GeneratedPlaylists();
    }

    private void Save(GeneratedPlaylists playlists)
    {
        try
        {
            var temp = _filePath + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, playlists, JsonOpts);
            File.Move(temp, _filePath, overwrite: true);
        }
        catch { }
    }
}

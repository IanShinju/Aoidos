using Aoidos.Core.Models;
using Aoidos.Core.Providers;

namespace Aoidos.Core.Services;

/// <summary>Everything Aoidos knows the user already likes or listens to, from every connected source.</summary>
public sealed record KnownMusic(IReadOnlyList<Track> Recent, IReadOnlyList<Track> MostPlayed, IReadOnlyList<Track> Liked);

/// <summary>
/// Builds playlists on this PC from the user's own music plus YouTube Music radios.
/// Each radio is one small request, asked one at a time; no audio is downloaded.
/// </summary>
public sealed class PlaylistGenerator
{
    private const int MixCount = 4;
    private const int TracksPerPlaylist = 30;
    private const int KnownPerMix = 18; // 60% known, 40% new
    private const int MinTracks = 10;
    private const int MinKnownPerMix = 6;
    private const int DiscoveryRadios = 4;

    // A radio can come back empty, so a few more artists are tried before giving up
    private const int SpareArtists = 6;

    private readonly Func<Track, CancellationToken, Task<IReadOnlyList<Track>>> _getRadio;
    private readonly List<Track> _pool;
    private readonly HashSet<string> _knownKeys;
    private readonly List<ArtistGroup> _artists;
    private readonly IReadOnlyList<Track> _recent;
    private readonly Dictionary<string, IReadOnlyList<Track>> _radios = [];
    private readonly HashSet<string> _usedInMixes = [];

    public PlaylistGenerator(KnownMusic known, Func<Track, CancellationToken, Task<IReadOnlyList<Track>>> getRadio)
    {
        _getRadio = getRadio;
        _recent = known.Recent;
        _pool = Distinct(known.MostPlayed.Concat(known.Recent).Concat(known.Liked));
        _knownKeys = _pool.Select(KeyOf).ToHashSet();
        _artists = RankArtists(known);
    }

    /// <summary>Four mixes, each starting from a different artist. The artists change from one day to the next.</summary>
    public async Task<IReadOnlyList<Playlist>> CreateMixesAsync(DateOnly day, CancellationToken ct = default)
    {
        var artists = PickArtists(MixCount + SpareArtists, seed: day.DayNumber).ToList();
        var mixes = await CreateMixesFromAsync(artists, MinKnownPerMix, day, ct).ConfigureAwait(false);

        // A brand-new account has too few known songs for a balanced mix, so there any is better than none
        return mixes.Count > 0 ? mixes : await CreateMixesFromAsync(artists, minKnown: 1, day, ct).ConfigureAwait(false);
    }

    private async Task<List<Playlist>> CreateMixesFromAsync(List<ArtistGroup> artists, int minKnown, DateOnly day, CancellationToken ct)
    {
        var mixes = new List<Playlist>();
        foreach (var artist in artists)
        {
            if (mixes.Count == MixCount)
                break;

            var radio = await GetArtistRadioAsync(artist, ct).ConfigureAwait(false);
            var tracks = radio.Count == 0 ? [] : ComposeMix(artist, radio);
            if (tracks.Count < MinTracks || tracks.Count(IsKnown) < minKnown)
                continue;

            _usedInMixes.UnionWith(tracks.Select(KeyOf));
            var number = mixes.Count + 1;
            mixes.Add(CreatePlaylist($"aoidos:mix:{number}:{day:yyyyMMdd}", $"Mix Aoidos {number}", DescribeArtists(tracks),
                "Parte do que você já ouve e completa com músicas novas. Muda todo dia.", $"M{number}", tracks));
        }

        return mixes;
    }

    /// <summary>Only songs that are not in the user's likes or history.</summary>
    public async Task<Playlist?> CreateDiscoveriesAsync(DateOnly weekStart, CancellationToken ct = default)
    {
        var found = new Dictionary<string, Candidate>();
        var radios = 0;

        // Radios already asked for today's mixes come first, which saves asking for others
        var artists = _artists.Where(a => _radios.ContainsKey(a.Key))
            .Concat(PickArtists(DiscoveryRadios + SpareArtists, seed: -weekStart.DayNumber))
            .DistinctBy(a => a.Key);
        foreach (var artist in artists)
        {
            if (radios == DiscoveryRadios)
                break;

            var radio = await GetArtistRadioAsync(artist, ct).ConfigureAwait(false);
            if (radio.Count == 0)
                continue;

            radios++;
            for (int i = 0; i < radio.Count; i++)
            {
                var key = KeyOf(radio[i]);
                if (_knownKeys.Contains(key) || _usedInMixes.Contains(key))
                    continue;

                if (!found.TryGetValue(key, out var candidate))
                    found[key] = candidate = new Candidate(radio[i], Position: i);
                candidate.Radios++;
            }
        }

        // Songs suggested by more than one of the user's artists are the safest bets, then artists they do not know yet
        var knownArtists = _artists.Select(a => a.Key).ToHashSet();
        var ranked = found.Values
            .OrderByDescending(c => c.Radios)
            .ThenBy(c => knownArtists.Contains(ArtistKeyOf(c.Track)))
            .ThenBy(c => c.Position)
            .Select(c => c.Track);
        var tracks = LimitPerArtist(ranked, maxPerArtist: 2).Take(TracksPerPlaylist).ToList();

        return tracks.Count < MinTracks
            ? null
            : CreatePlaylist($"aoidos:discoveries:{weekStart:yyyyMMdd}", "Descobertas da semana", "Músicas que você ainda não ouviu por aqui",
                "Só músicas fora das curtidas e do histórico que o Aoidos consegue ver. Muda toda segunda-feira.", "DS", tracks);
    }

    /// <summary>Songs that go well with something the user played recently.</summary>
    public async Task<Playlist?> CreateBecauseYouPlayedAsync(DateOnly day, CancellationToken ct = default)
    {
        foreach (var seed in _recent.Take(3))
        {
            var radio = await _getRadio(seed, ct).ConfigureAwait(false);
            var tracks = LimitPerArtist(Distinct(radio).Where(t => KeyOf(t) != KeyOf(seed)), maxPerArtist: 3)
                .Take(TracksPerPlaylist)
                .ToList();
            if (tracks.Count < MinTracks)
                continue;

            return CreatePlaylist($"aoidos:because:{day:yyyyMMdd}", $"Porque você ouviu {Shorten(seed.Title)}", $"Para quem gosta de {Shorten(seed.Artist)}",
                $"Músicas que combinam com {seed.Title}, de {seed.Artist}.", "PQ", tracks, seed.ArtworkUrl);
        }

        return null;
    }

    private async Task<IReadOnlyList<Track>> GetArtistRadioAsync(ArtistGroup artist, CancellationToken ct)
    {
        if (!_radios.TryGetValue(artist.Key, out var radio))
            _radios[artist.Key] = radio = await _getRadio(artist.Seed, ct).ConfigureAwait(false);
        return radio;
    }

    private List<Track> ComposeMix(ArtistGroup artist, IReadOnlyList<Track> radio)
    {
        var fresh = Distinct(radio).Where(t => !_usedInMixes.Contains(KeyOf(t))).ToList();
        var radioArtists = fresh.Select(ArtistKeyOf).ToHashSet();

        // The radio tells which of the user's own artists sound alike
        var familiar = Distinct(artist.Tracks
            .Concat(fresh.Where(IsKnown))
            .Concat(_pool.Where(t => radioArtists.Contains(ArtistKeyOf(t))))
            .Where(t => !_usedInMixes.Contains(KeyOf(t))));

        // Varied first; repeats an artist more only when there is little else to pick from
        var known = Distinct(LimitPerArtist(familiar, maxPerArtist: 4).Concat(LimitPerArtist(familiar, maxPerArtist: 8)))
            .Take(KnownPerMix)
            .ToList();

        // With few known songs the mix gets shorter instead of filling up with unknown ones
        var newCount = Math.Max(known.Count * (TracksPerPlaylist - KnownPerMix) / KnownPerMix, MinTracks - known.Count);
        var discoveries = LimitPerArtist(fresh.Where(t => !IsKnown(t)), maxPerArtist: 3).Take(newCount).ToList();

        return Blend(known, discoveries);
    }

    /// <summary>Spreads the shorter list evenly through the longer one, always opening with a known song.</summary>
    private static List<Track> Blend(List<Track> known, List<Track> discoveries)
    {
        var total = known.Count + discoveries.Count;
        var result = new List<Track>(total);
        int k = 0, d = 0;
        while (result.Count < total)
        {
            var isKnownNext = d >= discoveries.Count ||
                              (k < known.Count && (long)k * discoveries.Count <= (long)d * known.Count);
            result.Add(isKnownNext ? known[k++] : discoveries[d++]);
        }

        return result;
    }

    /// <summary>Random but repeatable for the same day; artists the user plays more come up more often.</summary>
    private IEnumerable<ArtistGroup> PickArtists(int count, int seed)
    {
        var random = new Random(seed);
        return _artists
            .Take(20)
            .Select(a => (Artist: a, Rank: Math.Pow(random.NextDouble(), 1.0 / a.Score)))
            .OrderByDescending(x => x.Rank)
            .Take(count)
            .Select(x => x.Artist);
    }

    private static List<ArtistGroup> RankArtists(KnownMusic known)
    {
        var scores = new Dictionary<string, double>();
        void AddScore(IEnumerable<Track> tracks, Func<Track, double> score)
        {
            foreach (var t in tracks)
                scores[KeyOf(t)] = scores.GetValueOrDefault(KeyOf(t)) + score(t);
        }

        AddScore(known.MostPlayed, t => 2 + Math.Min(t.PlayCount, 20));
        AddScore(known.Recent, _ => 2);
        AddScore(known.Liked, _ => 1);

        return Distinct(known.MostPlayed.Concat(known.Recent).Concat(known.Liked))
            .Where(t => HasRealArtist(t))
            .GroupBy(ArtistKeyOf)
            .Select(g => new ArtistGroup(
                g.Key,
                g.OrderByDescending(t => scores[KeyOf(t)]).ToList(),
                g.Sum(t => scores[KeyOf(t)])))
            .OrderByDescending(a => a.Score)
            .ToList();
    }

    private bool IsKnown(Track track) => _knownKeys.Contains(KeyOf(track));

    // The parser falls back to the service name when a video has no artist
    private static bool HasRealArtist(Track t) =>
        ArtistKeyOf(t).Length > 0 && !t.Artist.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase);

    private static string KeyOf(Track t) => $"{MusicProviderRouter.CleanForMatch(t.Title)}|{ArtistKeyOf(t)}";

    private static string ArtistKeyOf(Track t) => MusicProviderRouter.CleanForMatch(FirstArtistOf(t));

    // Spotify writes "A, B" and YouTube Music in Portuguese writes "A e B"
    private static string FirstArtistOf(Track t) =>
        t.Artist.Split([",", "&", "•", " e ", " x ", " feat"], StringSplitOptions.TrimEntries)[0];

    private static List<Track> Distinct(IEnumerable<Track> tracks) => tracks.DistinctBy(KeyOf).ToList();

    private static IEnumerable<Track> LimitPerArtist(IEnumerable<Track> tracks, int maxPerArtist)
    {
        var counts = new Dictionary<string, int>();
        foreach (var t in tracks)
        {
            var key = ArtistKeyOf(t);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            if (counts[key] <= maxPerArtist)
                yield return t;
        }
    }

    // Some YouTube uploads have a whole sentence as the title
    private static string Shorten(string text) => text.Length <= 40 ? text : text[..38].TrimEnd() + "…";

    private static string DescribeArtists(IReadOnlyList<Track> tracks)
    {
        var names = tracks.Where(HasRealArtist).DistinctBy(ArtistKeyOf).Take(3).Select(FirstArtistOf);
        return $"{string.Join(", ", names)} e mais";
    }

    private static Playlist CreatePlaylist(
        string id, string title, string subtitle, string description, string monogram, IReadOnlyList<Track> tracks, string? artworkUrl = null) => new()
    {
        Id = id,
        Title = title,
        Subtitle = subtitle,
        Description = description,
        Category = "Aoidos",
        SourceId = "aoidos",
        Tracks = tracks,
        AccentHex = "#D4A574",
        CoverStartHex = "#1B212A",
        CoverEndHex = "#0E1115",
        Monogram = monogram,
        ArtworkUrl = artworkUrl ?? tracks.FirstOrDefault(t => !string.IsNullOrEmpty(t.ArtworkUrl))?.ArtworkUrl
    };

    private sealed record ArtistGroup(string Key, IReadOnlyList<Track> Tracks, double Score)
    {
        // A YouTube song can start a radio directly; one from another source needs an extra search first
        public Track Seed => Tracks.Take(5).FirstOrDefault(t => t.SourceId == "youtube-music") ?? Tracks[0];
    }

    private sealed record Candidate(Track Track, int Position)
    {
        public int Radios { get; set; }
    }
}

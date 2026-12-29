using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aoidos.Core.Models;

namespace Aoidos.Core.Services;

/// <summary>
/// Tells whether a search result is the same recording as the wanted song. Search engines happily put a remix,
/// a cover or a "slowed + reverb" upload first, so those are only accepted when the wanted song is one too.
/// </summary>
public static partial class TrackMatcher
{
    /// <summary>Same title, same artist and nearly the same length: no need to look any further.</summary>
    public const int Certain = 120;

    private static readonly (string Kind, Regex Pattern)[] Variants =
    [
        ("slowed", SlowedRegex()),
        ("sped-up", SpedUpRegex()),
        ("reverb", ReverbRegex()),
        ("effect", EffectRegex()),
        ("remix", RemixRegex()),
        ("cover", CoverRegex()),
        ("instrumental", InstrumentalRegex()),
        ("acoustic", AcousticRegex()),
        ("live", LiveRegex()),
        ("excerpt", ExcerptRegex())
    ];

    private static readonly HashSet<string> AlteredKinds = ["slowed", "sped-up", "reverb", "effect"];

    /// <summary>A song whose speed, pitch or sound was changed by someone, such as "slowed + reverb" or "sped up".</summary>
    public static bool IsAltered(Track track) => VariantsOf(track.Title).Overlaps(AlteredKinds);

    /// <summary>The best result that really is the wanted song, or null when none is.</summary>
    public static Track? FindBest(Track wanted, IEnumerable<Track> results, int minScore = 1)
    {
        Track? best = null;
        var bestScore = minScore - 1;
        foreach (var result in results)
        {
            var score = Score(wanted, result);
            if (score > bestScore)
                (best, bestScore) = (result, score);
        }

        return best;
    }

    /// <summary>Zero means it is not the same recording; higher is a safer match.</summary>
    public static int Score(Track wanted, Track result)
    {
        if (!VariantsOf(wanted.Title).SetEquals(VariantsOf(result.Title)))
            return 0;

        var artists = ArtistsOf(wanted);
        var titleScore = ScoreTitle(wanted, result, artists);
        if (titleScore == 0)
            return 0;

        var resultArtist = $" {Normalize(result.Artist)} ";
        var isSameArtist = artists.Any(a => resultArtist.Contains($" {a} ", StringComparison.Ordinal));
        var isArtistInTitle = !isSameArtist && artists.Any(a => $" {Normalize(result.Title)} ".Contains($" {a} ", StringComparison.Ordinal));

        var areLengthsKnown = wanted.Duration > TimeSpan.Zero && result.Duration > TimeSpan.Zero;
        var difference = Math.Abs((wanted.Duration - result.Duration).TotalSeconds);

        // Someone else's upload, or a name written in another alphabet: only the length can confirm it.
        // Anything else by another artist is a cover.
        var mayBeSameArtist = isArtistInTitle || UsesOtherAlphabet(wanted.Artist) != UsesOtherAlphabet(result.Artist);
        var isSameRelease = !isSameArtist && titleScore == 60 && areLengthsKnown && difference <= 2 && IsSameAlbum(wanted, result);
        if (!isSameArtist && !isSameRelease && !(mayBeSameArtist && areLengthsKnown && difference <= 3 && titleScore >= 50))
            return 0;

        var lengthScore = !areLengthsKnown ? -10
            : difference <= 3 ? 30
            : difference <= 7 ? 20
            : difference <= 15 ? 5
            : difference <= 45 ? -50 // an official video with an intro is better than nothing
            : -1000;

        return Math.Max(0, titleScore + (isSameArtist ? 40 : isArtistInTitle || isSameRelease ? 20 : 0) + lengthScore);
    }

    /// <summary>
    /// Artists change names, and each service may keep a different one: "Dave La Garza" is "DLG." on YouTube.
    /// An album called like the song proves nothing, since covers are released that way too.
    /// </summary>
    private static bool IsSameAlbum(Track wanted, Track result)
    {
        var album = Normalize(wanted.Album);
        return album == Normalize(result.Album) &&
            WordsOf(album).Except(WordsOf(Normalize(wanted.Title))).Except(["single", "ep", "deluxe", "version"]).Any();
    }

    /// <summary>
    /// How sure it is that both are the same song, whatever the recording: 60 for the same title, 0 for another song.
    /// Enough to share the words, not the timing.
    /// </summary>
    public static int ScoreSong(Track wanted, Track result)
    {
        var artists = ArtistsOf(wanted);
        var resultArtists = ArtistsOf(result);
        var isSameArtist = artists.Any(a => resultArtists.Any(b => $" {a} ".Contains($" {b} ", StringComparison.Ordinal) || $" {b} ".Contains($" {a} ", StringComparison.Ordinal)));
        return isSameArtist ? ScoreTitle(wanted, result, artists) : 0;
    }

    /// <summary>False between a song and its remix, live or slowed-down version.</summary>
    public static bool IsSameVariant(Track wanted, Track result) => VariantsOf(wanted.Title).SetEquals(VariantsOf(result.Title));

    /// <summary>The title alone, without guests, "Official Video", "Slowed" and the like.</summary>
    public static string PlainTitle(string title) => CleanTitle(title);

    private static bool UsesOtherAlphabet(string name) => name.Any(c => char.IsLetter(c) && c > '\u024F');

    private static int ScoreTitle(Track wanted, Track result, IReadOnlyList<string> artists)
    {
        var wantedWords = WordsOf(CleanTitle(wanted.Title));
        var resultWords = WordsOf(CleanTitle(result.Title));
        if (wantedWords.Count == 0 || resultWords.Count == 0)
            return wanted.Title.Trim().Equals(result.Title.Trim(), StringComparison.OrdinalIgnoreCase) ? 60 : 0;

        // Uploads are often called "Artist - Song"
        var artistWords = artists.Concat(ArtistsOf(result)).SelectMany(WordsOf).ToHashSet();
        // Naming the album or the film the song is from does not make it another song
        var originWords = WordsOf(Normalize($"{wanted.Title} {wanted.Album}"));
        // Some catalogs put the original title next to the translated one: "斜光 - Rays of Light"
        var extra = resultWords.Count(x => !wantedWords.Contains(x) && !artistWords.Contains(x) && !originWords.Contains(x) && !UsesOtherAlphabet(x));
        var missing = wantedWords.Count(x => !resultWords.Contains(x) && !artistWords.Contains(x) && !UsesOtherAlphabet(x));
        var common = wantedWords.Count(resultWords.Contains);

        if (common == 0 || missing * 2 > wantedWords.Count || extra > 3 || (missing > 0 && extra > 0))
            return 0;

        return 60 - 10 * (extra + missing);
    }

    private static HashSet<string> VariantsOf(string title)
    {
        // Guests are left out: "part. the bootleg boy" is a name, not a bootleg
        var text = GuestsInBracketsRegex().Replace(Fold(title), " ");
        return Variants.Where(v => v.Pattern.IsMatch(text)).Select(v => v.Kind).ToHashSet();
    }

    private static List<string> ArtistsOf(Track track) =>
        ArtistSeparatorRegex().Split(track.Artist).Select(Normalize).Where(a => a.Length > 0).ToList();

    private static HashSet<string> WordsOf(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    private static string CleanTitle(string title)
    {
        var text = NoiseInBracketsRegex().Replace(Fold(title), " ");
        text = NoiseAfterDashRegex().Replace(text, " ");
        // Already compared as variants, and everyone writes them differently: "Sped Up", "speed up version"
        text = ReverbRegex().Replace(SpedUpRegex().Replace(SlowedRegex().Replace(text, " "), " "), " ");
        return Normalize(FeaturingRegex().Replace(text, " "));
    }

    private static string Normalize(string text) =>
        NotWordRegex().Replace(Fold(text).Replace("'", "").Replace("’", ""), " ").Trim();

    /// <summary>Lower case, no accents, and plain letters instead of the "fancy" ones some titles use.</summary>
    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                folded.Append(char.ToLowerInvariant(c));
        }

        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    // Titles also come spaced out, as in "s l o w e d"
    [GeneratedRegex(@"\bs ?l ?o ?w ?e ?d\b|\bslow(ed)? ?(down|version)\b|\bdaycore\b")]
    private static partial Regex SlowedRegex();

    [GeneratedRegex(@"\bs ?p ?e ?d ?u ?p\b|\bspe(e)?d(ed)? ?-?up\b|\bnightcore\b|\bacelerad[ao]\b")]
    private static partial Regex SpedUpRegex();

    [GeneratedRegex(@"\br ?e ?v ?e ?r ?b\b")]
    private static partial Regex ReverbRegex();

    [GeneratedRegex(@"\b8d\b|\bbass ?boost(ed)?\b|\bpitched\b|\b\d+ ?hz\b|\bloop(ed)?\b|\b\d+ ?(hours?|horas?|hrs?)\b")]
    private static partial Regex EffectRegex();

    [GeneratedRegex(@"\b(re-?mix(ed)?|rmx|bootleg|flip|mash-?up|refix)\b")]
    private static partial Regex RemixRegex();

    [GeneratedRegex(@"\b(cover(ed)?|tribute|karaoke|made famous|in the style of)\b")]
    private static partial Regex CoverRegex();

    [GeneratedRegex(@"\b(instrumental|karaoke|backing track)\b")]
    private static partial Regex InstrumentalRegex();

    [GeneratedRegex(@"\b(acoustic|acustic[oa]|unplugged|orchestral|reimagined|piano (version|instrumental|cover)|solo piano|lo-?fi (version|remix))\b")]
    private static partial Regex AcousticRegex();

    [GeneratedRegex(@"[\(\[][^\)\]]*\b(live|ao vivo|en vivo|festival|concert)\b|[-–|] *(live|ao vivo|en vivo)\b|\b(ao vivo|en vivo|live (at|from|in|on|session|performance))\b")]
    private static partial Regex LiveRegex();

    [GeneratedRegex(@"\b(snippet|preview|leak(ed)?|best part|melhor parte|teaser)\b")]
    private static partial Regex ExcerptRegex();

    [GeneratedRegex(@"[\(\[](feat|ft|part)\b[^\)\]]*[\)\]]")]
    private static partial Regex GuestsInBracketsRegex();

    [GeneratedRegex(@"[\(\[][^\)\]]*\b(feat|ft|part|with|com|prod|official|oficial|lyrics?|letra|legendad[ao]|audio|visuali[sz]er|video|clipe?|remaster(ed)?|bonus|deluxe|explicit|hd|hq|4k|from|soundtrack|ost)\b[^\)\]]*[\)\]]")]
    private static partial Regex NoiseInBracketsRegex();

    [GeneratedRegex(@" [-–|] (\d{4} )?(remaster|bonus|single version|album version|official|lyrics?|audio|legendad|from [""“”])\S*.*$")]
    private static partial Regex NoiseAfterDashRegex();

    [GeneratedRegex(@"\b(feat|ft)\b.*$|\b(official|lyrics?|legendad[ao]|audio|video|visuali[sz]er)\b")]
    private static partial Regex FeaturingRegex();

    [GeneratedRegex(@"\s*(?:,|&|•|/|\bfeat\b\.?|\bft\b\.?| e | x | and )\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistSeparatorRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWordRegex();
}

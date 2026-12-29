using System.Text.RegularExpressions;

namespace ModIt.Source.Nexus;

/// <summary>
/// Whether a file on a mod's page is for the user's game version. Authors write that in the file's name or description
/// ("Supports only v1.5.97", "1.6.640 and 1.6.1170+", "from 1.5.97 to 1.7.104", "AE"), and Nexus' primary file is often
/// only for the newest one. Only for Skyrim Special Edition, where a wrong file doesn't load.
/// </summary>
public static partial class GameVersionFit
{
    public enum Fit
    {
        /// <summary>It names other game versions only.</summary>
        No,
        Unknown,
        Yes,
    }

    // The versions Skyrim SE has had, so a mod's own "1.5.2" isn't taken for one.
    private const string V = @"v?1\.(?:5\.(?:3|16|23|39|50|53|62|73|80|97)|6\.[3-9]\d\d|6\.1[01]\d\d|7\.\d{2,4})(?:\.0)?(?![\d.]*\d)";

    [GeneratedRegex(@"(?<![\d.])(?<a>" + V + @")\s*(?:-|–|to|through)\s*(?<b>" + V + ")", RegexOptions.IgnoreCase)]
    private static partial Regex Range();

    [GeneratedRegex(@"(?<![\d.])(?<v>" + V + @")(?<up>\s*(?:\+|and (?:up|above|later|newer)|or (?:greater|later|newer|above|higher)))?", RegexOptions.IgnoreCase)]
    private static partial Regex One();

    [GeneratedRegex(@"\bup to (?:version )?(?<v>" + V + ")", RegexOptions.IgnoreCase)]
    private static partial Regex UpTo();

    // "1.6+", "1.6.x", "1.6x"
    [GeneratedRegex(@"(?<![\d.])v?1\.(?<minor>[5-7])(?:\.?x+|(?<up>\s*\+))", RegexOptions.IgnoreCase)]
    private static partial Regex Family();

    [GeneratedRegex(@"\b(?:all|any|every)\b[^.\n]{0,20}\bversions?\b|previous versions are (?:still )?(?:compatible|supported)", RegexOptions.IgnoreCase)]
    private static partial Regex Every();

    [GeneratedRegex(@"\bnot?\b[^.\n]{0,20}\b(?:work|support|compatible|for)", RegexOptions.IgnoreCase)]
    private static partial Regex Negated();

    [GeneratedRegex(@"<br\s*/?>|\[br\]|\r?\n", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    public static Fit Of(string name, string? description, string? gameVersion)
    {
        if (Parse(gameVersion) is not { } game)
        {
            return Fit.Unknown;
        }

        // GOG has versions of its own (1.6.659, 1.6.1179), and its files don't work with Steam's.
        var words = WordsOf(name);
        if (words.Contains("GOG") && !words.Contains("STEAM") && game.Build is not (659 or 1179))
        {
            return Fit.No;
        }

        // Lines that send people elsewhere ("Get the 1.6+ version here: https://…") or say what it isn't for don't count.
        var lines = LineBreak().Split(description ?? "").Where(l => !l.Contains("http", StringComparison.OrdinalIgnoreCase))
            .SelectMany(l => Sentence().Split(l)).Where(l => !Negated().IsMatch(l));
        // Either one saying yes is enough ("All in One (1.7.104)", described as "for all versions up to 1.7.104").
        var said = new[] { InText(name, game), InText(string.Join('\n', lines), game) };
        return said.Contains(Fit.Yes) ? Fit.Yes : said.Contains(Fit.No) ? Fit.No : ByEdition(words, game);
    }

    [GeneratedRegex(@"(?<=[A-Za-z)\d])\.\s+(?=[A-Z])")]
    private static partial Regex Sentence();

    private static Fit InText(string text, Version game)
    {
        var named = false;
        foreach (Match m in Range().Matches(text))
        {
            named = true;
            if (Parse(m.Groups["a"].Value) <= game && game <= Parse(m.Groups["b"].Value))
            {
                return Fit.Yes;
            }
        }

        foreach (Match m in One().Matches(text))
        {
            named = true;
            var v = Parse(m.Groups["v"].Value)!;
            if (v == game || (m.Groups["up"].Success && v <= game))
            {
                return Fit.Yes;
            }
        }

        foreach (Match m in Family().Matches(text))
        {
            named = true;
            var minor = int.Parse(m.Groups["minor"].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (minor == game.Minor || (m.Groups["up"].Success && minor <= game.Minor))
            {
                return Fit.Yes;
            }
        }

        if (UpTo().Match(text) is { Success: true } upTo)
        {
            return game <= Parse(upTo.Groups["v"].Value) ? Fit.Yes : Fit.No;
        }

        return Every().IsMatch(text) ? Fit.Yes : named ? Fit.No : Fit.Unknown;
    }

    /// <summary>"AE" means 1.6 and later, "VR" another game; plain "SE" is used for both, so it says nothing.</summary>
    private static Fit ByEdition(HashSet<string> words, Version game)
    {
        var ae = words.Contains("AE") || words.Contains("ANNIVERSARY");
        return ae && game.Minor >= 6 ? Fit.Yes
            : ae && !words.Contains("SE") ? Fit.No
            : words.Contains("VR") && !ae && !words.Contains("SE") ? Fit.No
            : Fit.Unknown;
    }

    private static HashSet<string> WordsOf(string name) => Words().Matches(name).Select(m => m.Value.ToUpperInvariant()).ToHashSet();

    [GeneratedRegex("[A-Za-z]+")]
    private static partial Regex Words();

    /// <summary>Major.minor.build, without a fourth number.</summary>
    private static Version? Parse(string? text) =>
        Version.TryParse(text?.TrimStart('v', 'V'), out var v) && v.Build >= 0 ? new Version(v.Major, v.Minor, v.Build) : null;
}

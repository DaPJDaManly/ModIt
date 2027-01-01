using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace ModIt.Core;

/// <summary>Which version to give a file the user uploads, from what was uploaded under the same name before.</summary>
public static partial class UploadVersions
{
    /// <summary>
    /// The newest version uploaded under this name for the game, by anyone who uploads to the same places; null when there's
    /// none. Capitals, spaces and punctuation in the name don't matter, as sources don't tell those names apart either.
    /// </summary>
    public static string? LastUploaded(this IModSources sources, string sourcePluginId, string gameKey, string name, string? fileType, bool fresh, CancellationToken cancellationToken) =>
        sources.LastUpload(sourcePluginId, gameKey, name, fileType, fresh, cancellationToken)?.LatestVersion.Trim();

    /// <summary>That upload itself, for its id too.</summary>
    public static SourcePackage? LastUpload(this IModSources sources, string sourcePluginId, string gameKey, string name, string? fileType, bool fresh, CancellationToken cancellationToken)
    {
        var words = Words(name);
        if (words.Length == 0)
        {
            return null;
        }

        // Some kinds of file have a list of their own (e.g. resource packs); the rest are listed with the mods.
        var lists = sources.SourcesFor(gameKey).FirstOrDefault(s => s.PluginId == sourcePluginId)?.ContentTypes ?? [];
        var context = new Dictionary<string, string> { ["contentType"] = fileType is not null && lists.Contains(fileType) ? fileType : "mod" };
        return sources.Search(sourcePluginId, gameKey, words, 200, cancellationToken, fresh ? ModSourcesExtensions.Fresh(context) : context)
            .Where(p => Words(p.Name) == words && p.LatestVersion.Trim().Length > 0)
            .OrderByDescending(p => p.LatestVersion.Trim(), Comparer<string>.Create(LooseVersion.Compare))
            .FirstOrDefault();
    }

    /// <summary>Whether sources take two names for the same one (see <see cref="LastUploaded"/>).</summary>
    public static bool SameName(string a, string b) => Words(a) == Words(b);

    /// <summary>
    /// The version to share a modlist as: 1.0.0 the first time, then the one after the last. One that has a date for its
    /// version (as ModIt suggested before) goes on with dates, since 1.0.0 would be lower and nobody would be asked to update.
    /// </summary>
    public static string NextForModlist(string? last, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(last))
        {
            return "1.0.0";
        }

        var next = DatePattern().IsMatch(last) ? now.ToString("yyyy.M.d-HHmm", CultureInfo.InvariantCulture) : Next(last);
        return next is not null && LooseVersion.Newer(last, next) is not null ? next : last.Trim() + ".1";
    }

    private static string Words(string name) => string.Join(' ', WordPattern().Matches(name.ToLowerInvariant()).Select(m => m.Value));

    /// <summary>
    /// The version after this one: its last number goes up by one ("1.3.3" → "1.3.4", "2.0-beta.1" → "2.0-beta.2"), and what
    /// follows the number stays ("1.2.0+mc1.21" → "1.2.1+mc1.21"). Null when it has no number to raise.
    /// </summary>
    public static string? Next(string version)
    {
        var match = PreReleasePattern().Match(version.Trim());
        if (!match.Success)
        {
            match = NumberPattern().Match(version.Trim());
        }

        if (!match.Success)
        {
            return null;
        }

        var number = match.Groups["n"].Value;
        var next = (BigInteger.Parse(number, NumberStyles.None, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
        return match.Groups["before"].Value + next.PadLeft(number.Length, '0') + match.Groups["after"].Value;
    }

    [GeneratedRegex(@"^\s*20[0-9]{2}\.[0-9]{1,2}\.[0-9]{1,2}(-[0-9]{1,4})?(\.[0-9]+)?\s*$")]
    private static partial Regex DatePattern();

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"^(?<before>[^+]*?(?:alpha|beta|preview|pre|rc|dev)[.-]?)(?<n>[0-9]{1,18})(?<after>\+.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreReleasePattern();

    [GeneratedRegex(@"^(?<before>[vV]?(?:[0-9]+\.)*)(?<n>[0-9]{1,18})(?<after>(?![0-9.]).*)?$")]
    private static partial Regex NumberPattern();
}

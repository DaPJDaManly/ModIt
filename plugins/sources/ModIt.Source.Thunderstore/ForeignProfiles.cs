using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;

namespace ModIt.Source.Thunderstore;

/// <summary>
/// Reads r2modman / Thunderstore Mod Manager profiles: a profile folder's mods.yml, or export.r2x from an exported .r2z.
/// Both are YAML lists of packages; this tolerant line reader handles exactly the fields ModIt needs (package name,
/// version major/minor/patch, enabled) and ignores everything else.
/// </summary>
public static partial class ForeignProfiles
{
    public static SourceReadProfileResult Parse(string yaml, string format)
    {
        string? profileName = null;
        var mods = new List<ForeignModDto>();
        int? entryIndent = null;
        Entry? current = null;

        void Flush()
        {
            if (current?.Name is { } name && PackageName().IsMatch(name))
            {
                var version = current.Major is null ? "0.0.0" : $"{current.Major}.{current.Minor ?? 0}.{current.Patch ?? 0}";
                mods.Add(new ForeignModDto(name, version, current.Enabled));
            }

            current = null;
        }

        foreach (var raw in yaml.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.TrimStart().StartsWith('#') || raw.Trim().Length == 0)
            {
                continue;
            }

            var indent = raw.Length - raw.TrimStart(' ').Length;
            var line = raw.Trim();
            if (line.StartsWith("- ", StringComparison.Ordinal) && (entryIndent is null || indent == entryIndent))
            {
                entryIndent ??= indent;
                Flush();
                current = new Entry();
                line = line[2..].Trim();
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                continue; // nested list item (e.g. dependencies)
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim().Trim('\'', '"');
            if (current is null)
            {
                if (key == "profileName")
                {
                    profileName = value;
                }

                continue;
            }

            switch (key)
            {
                case "name":
                    current.Name ??= value;
                    break;
                case "enabled":
                    current.Enabled = !value.Equals("false", StringComparison.OrdinalIgnoreCase);
                    break;
                case "major" when int.TryParse(value, out var major):
                    current.Major = major;
                    break;
                case "minor" when int.TryParse(value, out var minor):
                    current.Minor = minor;
                    break;
                case "patch" when int.TryParse(value, out var patch):
                    current.Patch = patch;
                    break;
            }
        }

        Flush();
        return new SourceReadProfileResult(profileName, mods, format);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_]+-[A-Za-z0-9_]+$")]
    private static partial Regex PackageName();

    private sealed class Entry
    {
        public string? Name { get; set; }

        public bool Enabled { get; set; } = true;

        public int? Major { get; set; }

        public int? Minor { get; set; }

        public int? Patch { get; set; }
    }
}

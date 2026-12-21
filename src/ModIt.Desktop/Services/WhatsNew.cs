using System.Globalization;
using System.Reflection;

namespace ModIt.Desktop.Services;

/// <summary>One change in an update: a short title, what it does, and the games it concerns (none: all).</summary>
public sealed record ReleaseEntry(string Title, string Description, IReadOnlyList<string> Games);

/// <summary>The changes of one kind in an update (e.g. "New Features").</summary>
public sealed record ReleaseSection(string Category, IReadOnlyList<ReleaseEntry> Entries);

/// <summary>
/// One update in the release notes (documentation/WHATS_NEW.md, format in documentation/RELEASE_NOTES.md). Its heading
/// line is its Id: ModIt remembers the newest one it showed.
/// </summary>
public sealed record ReleaseNotes(string Id, IReadOnlyList<ReleaseSection> Sections)
{
    public DateOnly? Date { get; init; }

    public string Title { get; init; } = "";

    public string? Version { get; init; }

    public string? Summary { get; init; }

    public string? Link { get; init; }

    public int EntryCount => Sections.Sum(s => s.Entries.Count);
}

/// <summary>
/// "What's New": the release notes built into ModIt, shown once after an update. ModIt remembers the newest update it
/// showed (a small file in its data folder), so each update appears one time.
/// </summary>
public static class WhatsNew
{
    public const string SeenFileName = "whats-new-seen.txt";

    /// <summary>At most this many updates are listed at once (someone who skipped many sees the latest ones).</summary>
    public const int MaxUpdates = 4;

    /// <summary>The categories, in the order shown. Others a note uses come after them.</summary>
    public static readonly string[] CategoryOrder = ["New Features", "Game Integrations", "Improvements", "Performance", "Fixes"];

    /// <summary>Categories shown prominently (title above its description); the rest are compact.</summary>
    public static readonly string[] MajorCategories = ["New Features", "Game Integrations"];

    /// <summary>
    /// Reads the notes: "## YYYY-MM-DD · Title" starts an update; "Version:", "Summary:" and "Link:" describe it;
    /// "### Category" starts a section; "- Title [Game, Game]: Description" is an entry. Updates with no entries are left out.
    /// </summary>
    public static IReadOnlyList<ReleaseNotes> Parse(string text)
    {
        var result = new List<ReleaseNotes>();
        ReleaseNotes? current = null;
        var sections = new List<(string Category, List<ReleaseEntry> Entries)>();

        void Finish()
        {
            if (current is not null)
            {
                var ordered = sections.Where(s => s.Entries.Count > 0)
                    .GroupBy(s => s.Category, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new ReleaseSection(g.First().Category, g.SelectMany(s => s.Entries).ToList()))
                    .OrderBy(s => Array.FindIndex(CategoryOrder, c => c.Equals(s.Category, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : CategoryOrder.Length)
                    .ToList();
                if (ordered.Count > 0)
                {
                    result.Add(current with { Sections = ordered });
                }
            }

            sections = [];
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Finish();
                var heading = line[3..].Trim();
                var dot = heading.IndexOf('·', StringComparison.Ordinal);
                var datePart = (dot < 0 ? heading : heading[..dot]).Trim();
                current = new ReleaseNotes(heading, [])
                {
                    Date = DateOnly.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
                    Title = dot < 0 ? heading : heading[(dot + 1)..].Trim(),
                };
            }
            else if (current is null)
            {
                continue;
            }
            else if (Field(line, "Version:") is { } version)
            {
                current = current with { Version = version };
            }
            else if (Field(line, "Summary:") is { } summary)
            {
                current = current with { Summary = summary };
            }
            else if (Field(line, "Link:") is { } link && link.StartsWith("https://", StringComparison.Ordinal))
            {
                current = current with { Link = link };
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                sections.Add((line[4..].Trim(), []));
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) && line.Length > 2)
            {
                if (sections.Count == 0)
                {
                    sections.Add(("Improvements", []));
                }

                sections[^1].Entries.Add(Entry(line[2..].Trim()));
            }
        }

        Finish();
        return result;
    }

    private static string? Field(string line, string name) =>
        line.StartsWith(name, StringComparison.OrdinalIgnoreCase) && line[name.Length..].Trim() is { Length: > 0 } value ? value : null;

    /// <summary>"Title [Game, Game]: Description"; without a title, the whole line is the description.</summary>
    private static ReleaseEntry Entry(string text)
    {
        var colon = text.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0)
        {
            return new ReleaseEntry("", text, []);
        }

        var title = text[..colon].Trim();
        var description = text[(colon + 2)..].Trim();
        IReadOnlyList<string> games = [];
        if (title.EndsWith(']') && title.LastIndexOf('[') is > 0 and var open)
        {
            games = title[(open + 1)..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            title = title[..open].Trim();
        }

        return new ReleaseEntry(title, description, games);
    }

    /// <summary>
    /// The updates not shown yet: those newer than the last one shown. When none was shown before (or it's no longer
    /// in the notes), just the newest.
    /// </summary>
    public static IReadOnlyList<ReleaseNotes> Unseen(IReadOnlyList<ReleaseNotes> notes, string? lastSeen)
    {
        if (notes.Count == 0)
        {
            return [];
        }

        var seenAt = lastSeen is null ? -1 : notes.ToList().FindIndex(u => u.Id == lastSeen);
        return seenAt < 0 ? [notes[0]] : notes.Take(Math.Min(seenAt, MaxUpdates)).ToList();
    }

    /// <summary>The notes built into this copy of ModIt.</summary>
    public static IReadOnlyList<ReleaseNotes> BuiltIn()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ModIt.Desktop.WhatsNew.md");
        if (stream is null)
        {
            return [];
        }

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Shows What's New once: if there are updates not shown yet, opens the window with them, then remembers the newest.</summary>
    public static async Task ShowIfNewAsync(IDialogService dialogs, string dataFolder, IReadOnlyList<ReleaseNotes> notes, string installedVersion, Action? opened = null)
    {
        var file = Path.Combine(dataFolder, SeenFileName);
        string? lastSeen = null;
        try
        {
            lastSeen = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (IOException)
        {
        }

        if (notes.Count == 0 || lastSeen == notes[0].Id)
        {
            return;
        }

        var unseen = Unseen(notes, lastSeen);
        try
        {
            Directory.CreateDirectory(dataFolder);
            File.WriteAllText(file, notes[0].Id); // remembered first, so a crash while it's open doesn't show it forever
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // can't remember it: better not to show it on every start
        }

        opened?.Invoke(); // its sound (Neon Discovery)
        await dialogs.ShowWhatsNewAsync(new ViewModels.WhatsNewViewModel(unseen, installedVersion));
    }
}

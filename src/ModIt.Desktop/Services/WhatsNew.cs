using System.Reflection;

namespace ModIt.Desktop.Services;

/// <summary>One update in the release notes: its heading (date and a short title) and what changed.</summary>
public sealed record UpdateNotes(string Id, IReadOnlyList<string> Changes);

/// <summary>
/// "What's new": the release notes built into ModIt (documentation/WHATS_NEW.md, newest first), shown once after an update. ModIt
/// remembers the newest update it showed (a small file in its data folder), so each update's list appears one time.
/// </summary>
public static class WhatsNew
{
    public const string SeenFileName = "whats-new-seen.txt";

    /// <summary>At most this many updates are listed at once (someone who skipped many sees the latest ones).</summary>
    public const int MaxUpdates = 4;

    /// <summary>Reads the notes: each "## " line starts an update, and its "- " lines are the changes.</summary>
    public static IReadOnlyList<UpdateNotes> Parse(string text)
    {
        var result = new List<UpdateNotes>();
        string? id = null;
        var changes = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (id is not null)
                {
                    result.Add(new UpdateNotes(id, changes));
                }

                id = line[3..].Trim();
                changes = [];
            }
            else if (id is not null && line.StartsWith("- ", StringComparison.Ordinal) && line.Length > 2)
            {
                changes.Add(line[2..].Trim());
            }
        }

        if (id is not null)
        {
            result.Add(new UpdateNotes(id, changes));
        }

        return result.Where(u => u.Changes.Count > 0).ToList();
    }

    /// <summary>
    /// The updates not shown yet: those newer than the last one shown. When none was shown before (or it's no longer
    /// in the notes), just the newest.
    /// </summary>
    public static IReadOnlyList<UpdateNotes> Unseen(IReadOnlyList<UpdateNotes> notes, string? lastSeen)
    {
        if (notes.Count == 0)
        {
            return [];
        }

        var seenAt = lastSeen is null ? -1 : notes.ToList().FindIndex(u => u.Id == lastSeen);
        return seenAt < 0 ? [notes[0]] : notes.Take(Math.Min(seenAt, MaxUpdates)).ToList();
    }

    /// <summary>The list as shown: each update's heading, then its changes.</summary>
    public static string Format(IReadOnlyList<UpdateNotes> updates) =>
        string.Join("\n\n", updates.Select(u => u.Id + "\n" + string.Join("\n", u.Changes.Select(c => "• " + c))));

    /// <summary>The notes built into this copy of ModIt.</summary>
    public static IReadOnlyList<UpdateNotes> BuiltIn()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ModIt.Desktop.WhatsNew.md");
        if (stream is null)
        {
            return [];
        }

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Shows what's new once: if there are updates not shown yet, lists them, then remembers the newest.</summary>
    public static async Task ShowIfNewAsync(IDialogService dialogs, string dataFolder, IReadOnlyList<UpdateNotes> notes)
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

        await dialogs.ShowInfoAsync("What's new in ModIt", Format(unseen), "Got it");
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Tests;

/// <summary>
/// What's New: release notes (documentation/WHATS_NEW.md) are read into updates with categories and entries, shown once
/// after an update in their own window, and written to the release notes standard (documentation/RELEASE_NOTES.md).
/// </summary>
public sealed class WhatsNewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "whatsnew-" + Guid.NewGuid().ToString("N")[..10]);

    private static readonly IReadOnlyList<ReleaseNotes> Notes = WhatsNew.Parse("""
        <!-- comment -->
        ## 2026-12-03 · Third
        Version: 1.2.0
        Summary: The third update.
        Link: https://example.test/notes
        ### Fixes
        - Tile Titles [Game A, Game B]: Titles no longer appear twice.
        ### New Features
        - Big Thing: Does a big thing.
        - A line with no title
        ### Odd Category
        - Other Thing: Something else.
        ## 2026-12-02 · Second
        ### Improvements
        - Faster: Loads faster.
        ## 2026-12-01 · Empty (left out: no changes)
        Summary: Nothing.
        ## 2026-12-01 · First
        ### Fixes
        - First Fix: Works now.
        """);

    [Fact]
    public void Notes_AreParsed_IntoUpdatesCategoriesAndEntries()
    {
        Assert.Equal(["2026-12-03 · Third", "2026-12-02 · Second", "2026-12-01 · First"], Notes.Select(n => n.Id));
        var third = Notes[0];
        Assert.Equal((new DateOnly(2026, 12, 3), "Third", "1.2.0", "The third update.", "https://example.test/notes"),
            (third.Date!.Value, third.Title, third.Version, third.Summary, third.Link));
        Assert.Equal(["New Features", "Fixes", "Odd Category"], third.Sections.Select(s => s.Category)); // the standard order, others after
        Assert.Equal(new ReleaseEntry("Big Thing", "Does a big thing.", []), third.Sections[0].Entries[0]);
        Assert.Equal(("", "A line with no title"), (third.Sections[0].Entries[1].Title, third.Sections[0].Entries[1].Description));
        Assert.Equal(["Game A", "Game B"], third.Sections[1].Entries[0].Games);
        Assert.Equal("Tile Titles", third.Sections[1].Entries[0].Title);
        Assert.Equal(4, third.EntryCount);
    }

    [Fact]
    public void OnlyUnseenUpdatesAreListed()
    {
        Assert.Equal(["2026-12-03 · Third"], WhatsNew.Unseen(Notes, null).Select(n => n.Id)); // first time: just the newest
        Assert.Equal(["2026-12-03 · Third", "2026-12-02 · Second"], WhatsNew.Unseen(Notes, "2026-12-01 · First").Select(n => n.Id));
        Assert.Empty(WhatsNew.Unseen(Notes, "2026-12-03 · Third"));
        Assert.Equal(["2026-12-03 · Third"], WhatsNew.Unseen(Notes, "an update no longer listed").Select(n => n.Id));
    }

    [Fact]
    public async Task ShownOnce_PerUpdate_WithTheInstalledVersion()
    {
        var dialogs = new FakeDialogs();
        await WhatsNew.ShowIfNewAsync(dialogs, _root, Notes, "0.9.0");
        var shown = Assert.Single(dialogs.WhatsNewShown);
        Assert.Equal("Version 0.9.0 · 3 December 2026", shown.VersionLine);
        Assert.Equal(["Third"], shown.Updates.Select(u => u.Title));
        Assert.True(shown.HasLink);
        Assert.False(shown.HasEarlier);
        Assert.Equal([true, false, false], shown.Updates[0].Sections.Select(s => s.IsMajor)); // New Features prominent; Fixes compact
        await WhatsNew.ShowIfNewAsync(dialogs, _root, Notes, "0.9.0"); // started again: nothing new
        Assert.Single(dialogs.WhatsNewShown);

        // Two newer updates: both, newest first, the earlier one under its own heading.
        var later = WhatsNew.Parse("## 2026-12-05 · Fifth\n### Fixes\n- Five: Fixed.\n## 2026-12-04 · Fourth\n### Fixes\n- Four: Fixed.\n" +
                                   string.Join("\n", Notes.Select(n => $"## {n.Id}\n### Fixes\n- X: Y.")));
        await WhatsNew.ShowIfNewAsync(dialogs, _root, later, "1.0.0");
        var next = dialogs.WhatsNewShown[^1];
        Assert.Equal(["Fifth", "Fourth"], next.Updates.Select(u => u.Title));
        Assert.Equal(("Includes 1 earlier update", "Fourth · 4 December 2026"), (next.EarlierText, next.Updates[1].Heading));
        Assert.True(next.Updates[1].IsEarlier);
    }

    /// <summary>
    /// The notes built into ModIt follow the release notes standard: each update has a date, version and summary; only
    /// the standard categories; each entry a short Title Case title and one-sentence description; headings unique.
    /// </summary>
    [Fact]
    public void BuiltInNotes_FollowTheReleaseNotesStandard()
    {
        var notes = WhatsNew.BuiltIn();
        Assert.NotEmpty(notes);
        Assert.Equal(notes.Count, notes.Select(n => n.Id).Distinct().Count());
        Assert.Equal(notes.Select(n => n.Date), notes.Select(n => n.Date).OrderDescending()); // newest first
        foreach (var update in notes)
        {
            Assert.True(update.Date is not null, $"{update.Id}: the heading starts with YYYY-MM-DD");
            Assert.False(string.IsNullOrWhiteSpace(update.Version), $"{update.Id}: Version:");
            Assert.InRange(update.Summary?.Length ?? 0, 10, 160);
            Assert.All(update.Sections, s => Assert.Contains(s.Category, WhatsNew.CategoryOrder));
            foreach (var entry in update.Sections.SelectMany(s => s.Entries))
            {
                Assert.InRange(entry.Title.Split(' ').Length, 1, 4);
                Assert.True(char.IsUpper(entry.Title[0]), $"'{entry.Title}': Title Case");
                Assert.InRange(entry.Description.Length, 10, 160);
                Assert.EndsWith(".", entry.Description, StringComparison.Ordinal);
                Assert.DoesNotContain("you can", entry.Description, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("!", entry.Description, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// The window for updates of every size, at a large and the smallest window: header (version and date) and footer
    /// (Got it) stay in view while a long list scrolls; closing with Got it or the close button returns to ModIt.
    /// MODIT_SCREENSHOTS saves whats-new-*.png.
    /// </summary>
    [Fact]
    public Task Window_Renders_ForUpdatesOfEverySize() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new Views.MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();

        var many = string.Join("\n", Enumerable.Range(1, 14).Select(i => $"- Change {i} [Game {(i % 3) + 1}]: Describes change number {i} in one short sentence."));
        var cases = new (string Name, IReadOnlyList<ReleaseNotes> Updates)[]
        {
            ("latest", [WhatsNew.BuiltIn()[0]]),
            ("major", [WhatsNew.BuiltIn().First(n => n.Sections.Any(s => s.Category == "New Features") && n.EntryCount >= 4)]),
            ("small", WhatsNew.Parse("## 2026-12-09 · Fixes\nVersion: 0.8.1\nSummary: Two fixes.\n### Fixes\n- Crash On Start: ModIt starts when its data folder is read-only.\n- Tile Spacing: Library tiles line up again.")),
            ("multi-game", WhatsNew.Parse("## 2026-12-09 · Game integrations\nVersion: 0.9.0\nSummary: Changes for three games.\n### Game Integrations\n" +
                "- Load Order [Skyrim]: Sorts plugins on deploy.\n- Mod Profiles [R.E.P.O.]: Imports profiles from other managers.\n- Shader Packs [Minecraft]: Installs shader packs with their settings.\n### Fixes\n- Shared Fix [Skyrim, Minecraft, R.E.P.O.]: Works in all three games.")),
            ("many", WhatsNew.Parse($"## 2026-12-09 · Large update\nVersion: 1.0.0\nSummary: A large update with many changes.\n### New Features\n{many}\n### Fixes\n{many}")),
            ("little-text", WhatsNew.Parse("## 2026-12-09 · Small\n### Improvements\n- One line only")),
        };

        foreach (var (width, height) in new[] { (1320, 840), (900, 600) })
        {
            window.Width = width;
            window.Height = height;
            foreach (var (name, updates) in cases)
            {
                var whatsNew = new WhatsNewViewModel(updates, "0.8.0-alpha");
                var showing = shell.DialogHost.ShowWhatsNewAsync(whatsNew);
                RenderingTests.Capture(window, $"whats-new-{name}-{width}");
                RenderingTests.AssertInteractiveControlsLabelled(window, $"what's new ({name})");

                // The header and the Got it button are fully inside the window, whatever the length.
                var gotIt = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Got it" && b.IsEffectivelyVisible);
                var version = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == whatsNew.VersionLine && t.IsEffectivelyVisible);
                foreach (var control in new Control[] { gotIt, version })
                {
                    var bottomRight = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
                    var topLeft = control.TranslatePoint(new Point(0, 0), window)!.Value;
                    Assert.True(topLeft.Y >= 0 && bottomRight.Y <= height && bottomRight.X <= width, $"{name} at {width}x{height}: {control} is cut off");
                }

                if (name == "many")
                {
                    var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().Last(s => s.IsEffectivelyVisible && s.FindAncestorOfType<Border>() is not null && s.Extent.Height > s.Viewport.Height);
                    Assert.True(scroller.Extent.Height > scroller.Viewport.Height); // the list scrolls; the window doesn't grow
                }

                (name == "small" ? whatsNew.CloseCommand : whatsNew.CloseCommand).Execute(null);
                Ui.Wait(showing);
                Assert.Null(shell.DialogHost.WhatsNew);
            }
        }

        window.Close();
    });

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

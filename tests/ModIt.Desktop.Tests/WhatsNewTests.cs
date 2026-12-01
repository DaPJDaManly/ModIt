using Avalonia.VisualTree;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.Tests;

/// <summary>What's new: the built-in notes are shown once after an update, listing what hasn't been shown yet.</summary>
public sealed class WhatsNewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "whatsnew-" + Guid.NewGuid().ToString("N")[..10]);

    private static readonly IReadOnlyList<UpdateNotes> Notes = WhatsNew.Parse("""
        <!-- comment -->
        ## 3 Dec · Third
        - c1
        - c2
        ## 2 Dec · Second
        - b1
        ## 1 Dec · Empty (dropped: no changes)
        ## 1 Dec · First
        - a1
        """);

    [Fact]
    public void Notes_AreParsed_AndOnlyUnseenUpdatesAreListed()
    {
        Assert.Equal(["3 Dec · Third", "2 Dec · Second", "1 Dec · First"], Notes.Select(n => n.Id));
        Assert.Equal(["c1", "c2"], Notes[0].Changes);
        Assert.Equal(["3 Dec · Third"], WhatsNew.Unseen(Notes, null).Select(n => n.Id)); // first time: just the newest
        Assert.Equal(["3 Dec · Third", "2 Dec · Second"], WhatsNew.Unseen(Notes, "1 Dec · First").Select(n => n.Id)); // skipped one: both
        Assert.Empty(WhatsNew.Unseen(Notes, "3 Dec · Third"));
        Assert.Equal(["3 Dec · Third"], WhatsNew.Unseen(Notes, "an update no longer listed").Select(n => n.Id));
        Assert.Equal("3 Dec · Third\n• c1\n• c2\n\n2 Dec · Second\n• b1", WhatsNew.Format(WhatsNew.Unseen(Notes, "1 Dec · First")));
    }

    [Fact]
    public async Task ShownOnce_PerUpdate()
    {
        var dialogs = new FakeDialogs();
        await WhatsNew.ShowIfNewAsync(dialogs, _root, Notes);
        Assert.Equal(("What's new in ModIt", "3 Dec · Third\n• c1\n• c2"), Assert.Single(dialogs.InfoShown));
        await WhatsNew.ShowIfNewAsync(dialogs, _root, Notes); // started again: nothing new
        Assert.Single(dialogs.InfoShown);

        // The next update: only its changes.
        var next = WhatsNew.Parse("## 4 Dec · Fourth\n- d1\n" + string.Join("\n", Notes.Select(n => $"## {n.Id}\n- {n.Changes[0]}")));
        await WhatsNew.ShowIfNewAsync(dialogs, _root, next);
        Assert.Equal("4 Dec · Fourth\n• d1", dialogs.InfoShown[^1].Message);
    }

    /// <summary>The notes built into ModIt: present, newest first, each heading unique (it's how ModIt remembers), and short.</summary>
    [Fact]
    public void BuiltInNotes_AreValid()
    {
        var notes = WhatsNew.BuiltIn();
        Assert.NotEmpty(notes);
        Assert.Equal(notes.Count, notes.Select(n => n.Id).Distinct().Count());
        Assert.All(notes, n => Assert.InRange(n.Changes.Count, 1, 8));
        Assert.All(notes.SelectMany(n => n.Changes), c => Assert.InRange(c.Length, 1, 160));
    }

    /// <summary>The pop-up: the built-in notes with one button and no Cancel (MODIT_SCREENSHOTS saves whats-new.png).</summary>
    [Fact]
    public Task PopUp_Renders() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var shell = new ViewModels.MainWindowViewModel(env.Services, new DialogHost());
        var window = new Views.MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        var shown = shell.DialogHost.ShowAsync(new DialogViewModel
        {
            Title = "What's new in ModIt", Message = WhatsNew.Format([WhatsNew.BuiltIn()[0]]), ConfirmText = "Got it", InfoOnly = true,
        });
        RenderingTests.Capture(window, "whats-new");
        RenderingTests.AssertInteractiveControlsLabelled(window, "what's new");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Content as string == "Cancel" && b.IsEffectivelyVisible);
        shell.DialogHost.Current!.ConfirmCommand.Execute(null);
        Assert.Equal("ok", Ui.Wait(shown));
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

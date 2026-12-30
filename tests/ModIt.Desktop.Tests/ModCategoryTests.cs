using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModIt.Core;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Tests;

/// <summary>The Mods tab's categories (only for the eye) and setting a mod's place in the load order by number.</summary>
public sealed class ModCategoryTests
{
    [Fact]
    public Task Categories_OrganizeTheList_WithoutChangingTheLoadOrder() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        const string gameId = "tg";
        env.Core.AddGame(new GameTypeDescriptor("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "detect"), "Test Game", env.GameDir, gameId);
        env.Core.CreateProfile(gameId, "Main");
        foreach (var name in new[] { "Aa", "Bb", "Cc", "Dd" })
        {
            env.Core.InstallMod(gameId, env.MakeZip(name, (name + ".txt", name)), name, "1", ModIt.Installation.InstallPlan.Everything("game"));
            env.Core.AddModToProfile(gameId, "Main", name);
        }

        var ws = new GameWorkspaceViewModel(env.Services, gameId, "Main");
        Ui.Wait(ws.LoadAsync());
        ws.SelectedSection = ws.Sections.First(s => s.Kind == "mods");
        string Rows() => string.Join(" ", ws.ModItems.Select(i => i is ModCategoryViewModel c ? $"[{c.Title}]" : i is ModRowViewModel m ? $"{m.Name}{m.Position}" : "?"));
        string Order() => string.Join(" ", env.Core.Library.ListProfileMods(env.Core.ResolveProfile(gameId, "Main").Id).OrderBy(m => m.Priority).Select(m => m.ModName));
        ModRowViewModel Mod(string name) => ws.Mods.Single(m => m.Name == name);
        ModCategoryViewModel Heading(string title) => ws.ModItems.OfType<ModCategoryViewModel>().Single(c => c.Title == title);
        Assert.Equal(("Aa1 Bb2 Cc3 Dd4", "View: Sort by", true), (Rows(), ws.ModViewText, ws.ShowModArrows));

        // The button goes to the other view and back; there, categories are added.
        ws.SwitchModViewCommand.Execute(null);
        Assert.Equal(("[Not in a category] Aa1 Bb2 Cc3 Dd4", "View: Category", false), (Rows(), ws.ModViewText, ws.ShowModArrows));
        env.Dialogs.Prompts.Enqueue(" Armor ");
        Ui.Wait(ws.AddCategoryCommand.ExecuteAsync(null));
        env.Dialogs.Prompts.Enqueue("Quests");
        Ui.Wait(ws.AddCategoryCommand.ExecuteAsync(null));
        env.Dialogs.Prompts.Enqueue("armor"); // taken
        Ui.Wait(ws.AddCategoryCommand.ExecuteAsync(null));
        Assert.Equal("[Armor] [Quests] [Not in a category] Aa1 Bb2 Cc3 Dd4", Rows());

        env.Dialogs.Choices.Enqueue(0);
        Ui.Wait(ws.MoveToCategoryCommand.ExecuteAsync(Mod("Dd")));
        env.Dialogs.Choices.Enqueue(0);
        Ui.Wait(ws.MoveToCategoryCommand.ExecuteAsync(Mod("Bb")));
        Assert.Equal("[Armor] Bb2 Dd4 [Quests] [Not in a category] Aa1 Cc3", Rows()); // inside one: load order
        Assert.Equal("Aa Bb Cc Dd", Order());

        // Dragged, two at once, onto a category; the one under the pointer is marked.
        var window = new Window { Content = new Views.GameWorkspaceView { DataContext = ws }, Width = 1280, Height = 860 };
        window.Show();
        Ui.Pump(TimeSpan.FromMilliseconds(200));
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ModList");
        Point At(object row)
        {
            var item = list.GetVisualDescendants().OfType<ListBoxItem>().Single(i => ReferenceEquals(i.DataContext, row));
            return item.TranslatePoint(new Point(400, item.Bounds.Height / 2), window)!.Value;
        }

        void Click(Point at, RawInputModifiers keys, MouseButton button = MouseButton.Left)
        {
            window.MouseMove(at, keys);
            window.MouseDown(at, button, keys);
            window.MouseUp(at, button, keys);
            Ui.Pump(TimeSpan.FromMilliseconds(60));
        }

        Click(At(Mod("Aa")), RawInputModifiers.Control);
        Click(At(Mod("Dd")), RawInputModifiers.Control);
        var (from, to) = (At(Mod("Aa")), At(Heading("Quests")));
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from - new Point(0, 10), RawInputModifiers.LeftMouseButton);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        Ui.Pump(TimeSpan.FromMilliseconds(60));
        Assert.True(Heading("Quests").IsDropTarget && Mod("Dd").IsDragged && !Heading("Armor").IsDropTarget);
        RenderingTests.Capture(window, "mods-category-drag");
        window.MouseUp(to, MouseButton.Left);
        Ui.Pump(TimeSpan.FromMilliseconds(100));
        Assert.Equal("[Armor] Bb2 [Quests] Aa1 Dd4 [Not in a category] Cc3", Rows());
        Assert.Equal("Aa Bb Cc Dd", Order());
        Assert.False(Heading("Quests").IsDropTarget || ws.Mods.Any(m => m.IsDragged || m.IsExpanded));
        RenderingTests.Capture(window, "mods-categories");
        RenderingTests.AssertInteractiveControlsLabelled(window, "mods by category");

        // Right-click: its menu, and its place by number, in both views. Nothing else of the category changes.
        Click(At(Mod("Cc")), RawInputModifiers.None, MouseButton.Right);
        var grid = list.GetVisualDescendants().OfType<Grid>().First(g => ReferenceEquals(g.DataContext, Mod("Cc")) && g.ContextFlyout is not null);
        Assert.True(grid.ContextFlyout!.IsOpen);
        var menu = ((MenuFlyout)grid.ContextFlyout).Items.OfType<MenuItem>().ToList();
        Assert.Equal(["Change load order…", "Move to category…"], menu.Where(i => i.IsVisible).Select(i => (string)i.Header!));
        Assert.All(menu.Take(2), i => Assert.True(i.Command is not null && ReferenceEquals(i.CommandParameter, Mod("Cc"))));
        RenderingTests.Capture(window, "mods-right-click");
        grid.ContextFlyout.Hide();
        window.Close();

        void Place(string mod, string answer)
        {
            env.Dialogs.Prompts.Enqueue(answer);
            Ui.Wait(ws.ChangeModPlaceCommand.ExecuteAsync(Mod(mod)));
        }

        Place("Dd", "1");
        Assert.Equal("Dd Aa Bb Cc", Order());
        Assert.Equal("[Armor] Bb3 [Quests] Dd1 Aa2 [Not in a category] Cc4", Rows());
        ws.SwitchModViewCommand.Execute(null);
        Place("Dd", "3");
        Assert.Equal(("Aa Bb Dd Cc", "Aa1 Bb2 Dd3 Cc4"), (Order(), Rows()));
        foreach (var wrong in new[] { "0", "5", "two" })
        {
            Place("Dd", wrong);
        }

        Assert.Equal("Aa Bb Dd Cc", Order());
        ws.SwitchModViewCommand.Execute(null);

        // Hidden mods show when they're searched for; empty categories don't while searching.
        Heading("Quests").ToggleCommand.Execute(null);
        Assert.Equal("[Armor] Bb2 [Quests] [Not in a category] Cc4", Rows());
        ws.ModSearch = "aa";
        Assert.Equal("[Quests] Aa1", Rows());
        ws.ModSearch = "";

        // Kept for this modlist and its copies; a renamed, moved or deleted category never touches its mods.
        Heading("Quests").MoveUpCommand.Execute(null);
        env.Dialogs.Prompts.Enqueue("Gear");
        Ui.Wait(Heading("Armor").RenameCommand.ExecuteAsync(null));
        Heading("Quests").ToggleCommand.Execute(null);
        const string Now = "[Quests] Aa1 Dd3 [Gear] Bb2 [Not in a category] Cc4";
        Assert.Equal(Now, Rows());
        env.Core.DuplicateProfile(gameId, "Main", "Copy");
        Assert.Equal(["Quests", "Gear"], env.Core.ModCategoriesOf(gameId, "Copy").Categories.Select(c => c.Name));
        ws = new GameWorkspaceViewModel(env.Services, gameId, "Main");
        Ui.Wait(ws.LoadAsync());
        ws.SelectedSection = ws.Sections.First(s => s.Kind == "mods");
        Assert.Equal(Now, Rows());
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(Heading("Quests").DeleteCommand.ExecuteAsync(null));
        Assert.Equal(("[Gear] Bb2 [Not in a category] Aa1 Dd3 Cc4", "Aa Bb Dd Cc"), (Rows(), Order()));
        env.Core.DeleteProfile(gameId, "Copy");
        env.Core.CreateProfile(gameId, "Copy");
        Assert.Empty(env.Core.ModCategoriesOf(gameId, "Copy").Categories);
        Assert.Throws<ModItException>(() => env.Core.SetModCategories(gameId, "Main", new ModCategories(true, [new("A", []), new("a", [])])));
    });
}

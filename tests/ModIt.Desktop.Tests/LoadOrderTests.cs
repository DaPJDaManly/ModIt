using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModIt.Core;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Tests;

/// <summary>The Plugins page: each plugin's place, switch and problems, found by search and filter, for each modlist.</summary>
public sealed class LoadOrderTests
{
    [Fact]
    public Task Plugins_ShowTheirState_AndTurnOffForOneModlist() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv(gameTypes: new Games());
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        env.Core.AddGame(Games.Type, "Test Game", env.GameDir, "tg");
        env.Core.CreateProfile("tg", "Main");
        env.Core.InstallMod("tg", env.MakeZip("quest", ("quest.txt", "x")), "Quest", "1", ModIt.Installation.InstallPlan.Everything("data"));
        env.Core.AddModToProfile("tg", "Main", "Quest");
        env.Core.InstallMod("tg", env.MakeZip("rocks", ("rocks.txt", "x")), "Rocks", "1", ModIt.Installation.InstallPlan.Everything("data"));
        env.Core.AddModToProfile("tg", "Main", "Rocks");
        env.Core.InstallMod("tg", env.MakeZip("copy", ("Replaced.esp", "x")), "Quest Copy", "1", ModIt.Installation.InstallPlan.Everything("data")); // has one, though not in the list
        env.Core.AddModToProfile("tg", "Main", "Quest Copy");
        var ws = new GameWorkspaceViewModel(env.Services, "tg", "Main");
        Ui.Wait(ws.LoadAsync());
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "order");

        PluginRowViewModel Row(string name) => ws.VisiblePlugins.Single(p => p.Name == name);
        Assert.Equal(["Base.esm", "Lib.esm", "Quest.esp", "Old.esp", "Bad.esp"], ws.VisiblePlugins.Select(p => p.Name));
        Assert.Equal((4, 0, 1, 1), (ws.EnabledPluginCount, ws.DisabledPluginCount, ws.PluginErrorCount, ws.PluginWarningCount));
        Assert.False(Row("Base.esm").CanToggle);
        Assert.False(Row("Bad.esp").CanToggle);
        Assert.Equal("From Quest", Row("Quest.esp").ModText);
        Assert.Equal(("Rocks", true), (ws.ModsWithoutPluginsNames, ws.ModsWithoutPluginsText.StartsWith("1 enabled mod has no plugin file", StringComparison.Ordinal)));

        // Turned off: the row stays where it is and open, and what needs it says so.
        var lib = Row("Lib.esm");
        var quest = Row("Quest.esp");
        quest.ToggleDetailsCommand.Execute(null);
        lib.Enabled = false;
        Until(() => lib.IsOff && quest.HasErrors, "the plugin is off and the one that needs it has an error");
        Assert.Same(lib, Row("Lib.esm"));
        Assert.True(quest.IsExpanded);
        Assert.Equal("–", lib.Index);
        Assert.Equal((3, 1, 2), (ws.EnabledPluginCount, ws.DisabledPluginCount, ws.PluginErrorCount));

        var window = new Avalonia.Controls.Window { Content = new Views.GameWorkspaceView { DataContext = ws }, Width = 1280, Height = 860 };
        window.Show();
        RenderingTests.Capture(window, "plugins-list");
        RenderingTests.AssertInteractiveControlsLabelled(window, "plugins list");
        window.Close();

        ws.PluginFilter = "Disabled";
        Assert.Equal(["Lib.esm"], ws.VisiblePlugins.Select(p => p.Name));
        ws.PluginFilter = "With problems";
        Assert.Equal(["Quest.esp", "Old.esp", "Bad.esp"], ws.VisiblePlugins.Select(p => p.Name));
        ws.PluginFilter = "All plugins";
        ws.PluginSearch = "from quest";
        Assert.Equal(["Quest.esp"], ws.VisiblePlugins.Select(p => p.Name));
        ws.PluginSearch = "nothing like it";
        Assert.True(ws.NoVisiblePlugins);

        // Only this modlist's; a copy of it starts with the same choices, a shared file carries them, and they go with it.
        env.Core.CreateProfile("tg", "Other");
        Assert.True(IsOn("Other"));
        env.Core.DuplicateProfile("tg", "Main", "Copy");
        Assert.False(IsOn("Copy"));
        env.Core.SetPluginEnabled("tg", "Copy", "LIB.ESM", true);
        Assert.True(IsOn("Copy"));
        Assert.False(IsOn("Main"));
        var file = Path.Combine(env.Root, "main.mwlist");
        env.Core.Modlists.Export("tg", "Main", file);
        env.Core.Modlists.Import(env.Core.Modlists.Preview(ModIt.Modlists.ModlistFile.Read(file)), "Imported");
        Assert.False(IsOn("Imported"));
        env.Core.DeleteProfile("tg", "Main");
        env.Core.CreateProfile("tg", "Main");
        Assert.True(IsOn("Main"));
        Assert.Throws<ModItException>(() => env.Core.SetPluginEnabled("tg", "Main", "../x.esp", false));

        bool IsOn(string modlist) => env.Core.PreviewDeploy("tg", modlist).Generated!.Plugins.Single(p => p.Name == "Lib.esm").IsActive;
    });

    /// <summary>Moving plugins: arrows on the row under the pointer, dragging, and several at once with Ctrl or Shift.</summary>
    [Fact]
    public Task Plugins_MoveByArrowsAndDragging_OneOrSeveral() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv(gameTypes: new Games());
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        env.Core.AddGame(Games.Type, "Test Game", env.GameDir, "tg");
        env.Core.CreateProfile("tg", "Main");
        var ws = new GameWorkspaceViewModel(env.Services, "tg", "Main");
        Ui.Wait(ws.LoadAsync());
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "order");
        var window = new Window { Content = new Views.GameWorkspaceView { DataContext = ws }, Width = 1280, Height = 860 };
        window.Show();
        Ui.Pump(TimeSpan.FromMilliseconds(200));
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "PluginList");
        var line = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PluginDropLine");

        ListBoxItem Item(string name) => list.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is PluginRowViewModel p && p.Name == name);
        Point At(string name, double y = 0.5) => Item(name).TranslatePoint(new Point(400, Item(name).Bounds.Height * y), window)!.Value;
        StackPanel Arrows(string name) => Item(name).GetVisualDescendants().OfType<StackPanel>().Single(s => s.Classes.Contains("rowArrows"));
        string Shown() => string.Join(" ", ws.VisiblePlugins.Select(p => p.Name[..^4]));
        string Saved() => string.Join(" ", env.Core.PreviewDeploy("tg", "Main").Generated!.Plugins.Select(p => p.Name[..^4]));
        string Picked() => string.Join(" ", ws.VisiblePlugins.Where(ws.SelectedPlugins.Contains).Select(p => p.Name[..^4]));
        void Click(Point point, RawInputModifiers keys = RawInputModifiers.None)
        {
            window.MouseMove(point, keys);
            window.MouseDown(point, MouseButton.Left, keys);
            window.MouseUp(point, MouseButton.Left, keys);
            Ui.Pump(TimeSpan.FromMilliseconds(60));
        }

        void Drag(Point from, Point to)
        {
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Point(0, 10), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Ui.Pump(TimeSpan.FromMilliseconds(60));
        }

        void Drop(Point at) => window.MouseUp(at, MouseButton.Left);
        void Becomes(string order)
        {
            Ui.Wait(ws.PluginMove);
            Ui.Pump(TimeSpan.FromMilliseconds(60));
            Assert.Equal((order, order), (Shown(), Saved()));
        }

        // Arrows: only on the row the pointer is on, and none on the game's own files or broken ones.
        Assert.False(ws.HasPluginOrder);
        window.MouseMove(At("Old.esp"));
        Ui.Pump(TimeSpan.FromMilliseconds(60));
        Assert.Equal((1, 0), (Arrows("Old.esp").Opacity, Arrows("Quest.esp").Opacity));
        Assert.False(Arrows("Base.esm").IsVisible || Arrows("Bad.esp").IsVisible);
        RenderingTests.Capture(window, "plugins-hover");
        var up = Arrows("Old.esp").Children.OfType<Button>().First();
        Click(up.TranslatePoint(new Point(up.Bounds.Width / 2, up.Bounds.Height / 2), window)!.Value);
        Becomes("Base Lib Old Quest Bad");
        Until(() => ws.HasPluginOrder, "the automatic order can be brought back");

        // Dragged to the top: it goes after the game's own files.
        var top = At("Base.esm", 0.1);
        Drag(At("Quest.esp"), top);
        Assert.True(line.IsVisible);
        Assert.True(ws.VisiblePlugins.Single(p => p.Name == "Quest.esp").IsDragged);
        RenderingTests.Capture(window, "plugins-drag");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Ui.Pump(TimeSpan.FromMilliseconds(60));
        Drop(top);
        Assert.False(line.IsVisible);
        Assert.Equal("Base Lib Old Quest Bad", Shown()); // Escape: nothing moved
        Drag(At("Old.esp"), top);
        Drop(top);
        Becomes("Base Old Lib Quest Bad");
        Assert.All(ws.VisiblePlugins, p => Assert.False(p.IsExpanded)); // dragging isn't a click

        // Too far: a plugin stays after the ones it needs.
        Drag(At("Quest.esp"), top);
        Drop(top);
        Becomes("Base Lib Quest Old Bad");
        Until(() => env.Services.Notifications.History.Any(n => n.Title == "Some plugins stayed in place"), "it says why");

        // Shift picks a range and Ctrl adds or takes out one, without opening rows.
        Click(At("Lib.esm"), RawInputModifiers.Control);
        Click(At("Old.esp"), RawInputModifiers.Shift);
        Assert.Equal("Lib Quest Old", Picked());
        Click(At("Lib.esm"), RawInputModifiers.Control);
        Assert.Equal("Quest Old", Picked());
        Assert.All(ws.VisiblePlugins, p => Assert.False(p.IsExpanded));

        // Only a row's arrow opens it.
        var lib = window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is PluginRowViewModel { Name: "Lib.esm" });
        RenderingTests.ClickMiddle(window, RenderingTests.ArrowOf(lib));
        Assert.Equal("Lib.esm", ws.VisiblePlugins.Single(p => p.IsExpanded).Name);
        RenderingTests.ClickMiddle(window, RenderingTests.ArrowOf(lib));
        Assert.Equal("Quest Old", Picked()); // and doesn't change what's picked

        // They move together, stay picked, and a plain click picks one again.
        Click(At("Old.esp"), RawInputModifiers.Control);
        Click(At("Lib.esm"), RawInputModifiers.Control);
        Assert.Equal("Lib Quest", Picked());
        Drag(At("Lib.esm"), At("Bad.esp", 0.9));
        RenderingTests.Capture(window, "plugins-drag-several");
        Drop(At("Bad.esp", 0.9));
        Becomes("Base Old Lib Quest Bad");
        Assert.Equal("Lib Quest", Picked());
        ws.MovePluginUpCommand.Execute(null);
        Becomes("Base Lib Quest Old Bad");
        ws.MovePluginDownCommand.Execute(ws.VisiblePlugins[1]);
        Becomes("Base Old Lib Quest Bad");
        ws.MovePluginDownCommand.Execute(null); // already last

        // Several quick steps: each counts from what's shown, not from an older answer.
        foreach (var (command, order) in new[] { (ws.MovePluginDownCommand, "Base Lib Quest Old Bad"), (ws.MovePluginUpCommand, "Base Old Lib Quest Bad") })
        {
            command.Execute(ws.VisiblePlugins.Single(p => p.Name == "Old.esp"));
            Ui.Pump(TimeSpan.FromMilliseconds(30));
            command.Execute(ws.VisiblePlugins.Single(p => p.Name == "Old.esp"));
            Becomes(order);
        }

        Click(At("Quest.esp"));
        Assert.Equal("Quest", Picked());
        window.Close();

        // Copies and shared files keep the order; the automatic one comes back when asked for.
        env.Core.DuplicateProfile("tg", "Main", "Copy");
        var file = Path.Combine(env.Root, "main.mwlist");
        env.Core.Modlists.Export("tg", "Main", file);
        env.Core.Modlists.Import(env.Core.Modlists.Preview(ModIt.Modlists.ModlistFile.Read(file)), "Imported");
        Assert.All(new[] { "Copy", "Imported" }, m => Assert.Equal("Old.esp", env.Core.PreviewDeploy("tg", m).Generated!.Plugins[1].Name));
        Ui.Wait(ws.ResetPluginOrderCommand.ExecuteAsync(null));
        Assert.Equal("Base Lib Quest Old Bad", Shown());
        Assert.False(ws.HasPluginOrder);
        Assert.Throws<ModItException>(() => env.Core.SetPluginOrder("tg", "Main", ["../x.esp"]));
    });

    private static void Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            Ui.Pump(TimeSpan.FromMilliseconds(50));
        }

        Assert.True(done(), what);
    }

    private sealed class Games : IGameIntegrations
    {
        public static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "", ["data"] = "Data" }, "folder")
        {
            GeneratesFiles = true,
        };

        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => new(ModIt.Installation.InstallPlan.Everything("data"), null, null, []);

        public GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken)
        {
            var lib = context.LoadOrderStates.GetValueOrDefault("Lib.esm", true);
            List<string> order = [.. context.LoadOrder, .. new[] { "Lib.esm", "Quest.esp", "Old.esp" }.Except(context.LoadOrder)];
            if (order.IndexOf("Lib.esm") > order.IndexOf("Quest.esp"))
            {
                order.Remove("Lib.esm"); // Quest needs it
                order.Insert(order.IndexOf("Quest.esp"), "Lib.esm");
            }

            return new GeneratedFiles([], [], ["Base.esm"])
            {
                Plugins = new LoadOrderPlugin[]
                {
                    new("Base.esm", LoadOrderPlugin.Active) { Index = "00", Kind = "Master", Required = true },
                    new("Lib.esm", lib ? LoadOrderPlugin.Active : LoadOrderPlugin.Inactive) { Index = lib ? "01" : null, Kind = "Master", Movable = true },
                    new("Quest.esp", LoadOrderPlugin.Active) { Index = "FE:000", Kind = "Light", Movable = true, Mod = "Quest", Masters = ["Base.esm", "Lib.esm"], Notes = lib ? [] : [("error", "It needs Lib.esm, which is turned off. The game will crash on start.")] },
                    new("Old.esp", LoadOrderPlugin.Active) { Index = "02", Kind = "Plugin", Movable = true, Notes = [("warning", "It was saved for an older version of the game.")] },
                    new("Bad.esp", LoadOrderPlugin.Failed) { Notes = [("error", "It isn't a valid plugin file, so it isn't loaded.")] },
                }.OrderBy(p => p.Name == "Base.esm" ? -1 : p.Name == "Bad.esp" ? 99 : order.IndexOf(p.Name)).ToList(),
            };
        }
    }
}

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
            return new GeneratedFiles([], [], ["Base.esm"])
            {
                Plugins =
                [
                    new("Base.esm", LoadOrderPlugin.Active) { Index = "00", Kind = "Master", Required = true },
                    new("Lib.esm", lib ? LoadOrderPlugin.Active : LoadOrderPlugin.Inactive) { Index = lib ? "01" : null, Kind = "Master" },
                    new("Quest.esp", LoadOrderPlugin.Active) { Index = "FE:000", Kind = "Light", Mod = "Quest", Masters = ["Base.esm", "Lib.esm"], Notes = lib ? [] : [("error", "It needs Lib.esm, which is turned off. The game will crash on start.")] },
                    new("Old.esp", LoadOrderPlugin.Active) { Index = "02", Kind = "Plugin", Notes = [("warning", "It was saved for an older version of the game.")] },
                    new("Bad.esp", LoadOrderPlugin.Failed) { Notes = [("error", "It isn't a valid plugin file, so it isn't loaded.")] },
                ],
            };
        }
    }
}

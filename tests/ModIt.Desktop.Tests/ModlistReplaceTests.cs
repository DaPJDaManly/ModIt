using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;

namespace ModIt.Desktop.Tests;

/// <summary>Importing a modlist that's here already, for a game whose modlists are setups of their own (an instance each).</summary>
public sealed class ModlistReplaceTests
{
    private static readonly GameTypeDescriptor Type = new("test.sets", "sets", "Set Game", null, new Dictionary<string, string> { ["instance"] = "" }, "folder")
    {
        ManagedFolder = "Set Game",
        Settings =
        [
            new("version", "Version", ["1.20", "1.21"], "1.21", null) { Locked = true },
            new("loader", "Loader version", ["a", "b"], "a", null) { NeedsSetup = true },
            new("memory", "Memory", ["2", "4"], "2", null) { Kind = "memory" },
        ],
        ShareableFiles = [new("instance", "options.txt", "Options")],
    };

    [Fact]
    public async Task Replacing_KeepsTheInstance_AndGivesItTheImportedModsSettingsAndFiles()
    {
        using var env = new DesktopTestEnv(gameTypes: new Types());
        var core = env.Core;
        string Folder(string id) => core.ResolveInstallation(id).RootPath;
        string Mods(string id) => string.Join(", ", core.Library.ListProfileMods(core.ResolveProfile(id, "Main").Id).Select(m => m.ModName));
        string Setting(string id, string key) => core.SettingsOf(id)[key];
        var theirs = env.MakeZip("Theirs", ("theirs.txt", "theirs"));
        string Make(string id, string version, string loader)
        {
            core.CreateManagedGame(Type, id, id, new Dictionary<string, string> { ["version"] = version, ["loader"] = loader, ["memory"] = "4" });
            core.CreateProfile(id, "Main");
            core.InstallMod(id, theirs, "Theirs", "1.0");
            core.AddModToProfile(id, "Main", "Theirs");
            File.WriteAllText(Path.Combine(Folder(id), "options.txt"), "theirs");
            var file = Path.Combine(env.Root, id + ".mwlist");
            core.Modlists.Export(id, "Main", file, "World", files: Type.ShareableFiles);
            return file;
        }

        // The friend's list, and one of the same name for another game version.
        var file = Make("World", "1.21", "b");
        var older = Make("Older", "1.20", "b");

        // Mine, since changed: another loader version and memory, another mod, other options, and a save.
        core.UpdateGameSettings("World", new Dictionary<string, string> { ["version"] = "1.21", ["loader"] = "a", ["memory"] = "2" });
        core.RemoveModFromProfile("World", "Main", "Theirs");
        core.InstallMod("World", env.MakeZip("Mine", ("mine.txt", "mine")), "Mine", "1.0");
        core.AddModToProfile("World", "Main", "Mine");
        File.WriteAllText(Path.Combine(Folder("World"), "options.txt"), "mine");
        Directory.CreateDirectory(Path.Combine(Folder("World"), "saves"));
        File.WriteAllText(Path.Combine(Folder("World"), "saves", "level.dat"), "my world");

        var page = new GameGroupViewModel(env.Services, Type.Key);
        await page.LoadAsync();
        async Task Import(string path)
        {
            env.Dialogs.Files.Enqueue(path);
            await page.ImportModlistFileCommand.ExecuteAsync(null);
        }

        // Made for another game version: it can only be a copy. Declined here.
        env.Dialogs.Confirms.Enqueue(false);
        await Import(older);
        env.Dialogs.Choices.Enqueue(null); // cancel
        await Import(file);
        Assert.Equal(("Mine", "a", 2), (Mods("World"), Setting("World", "loader"), core.Library.ListGames().Count));

        env.Dialogs.Choices.Enqueue(0); // replace
        await Import(file);
        Assert.Contains("settings files shared with the import replace yours", env.Dialogs.ChooseMessages[^1], StringComparison.Ordinal);
        Assert.Equal(("Theirs", "b", 2), (Mods("World"), Setting("World", "loader"), core.Library.ListGames().Count));
        Assert.Equal("2", Setting("World", "memory")); // this PC's own
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(Folder("World"), "options.txt")));
        Assert.Equal("my world", File.ReadAllText(Path.Combine(Folder("World"), "saves", "level.dat")));
        Assert.DoesNotContain(page.Instances, i => i.IsImporting);
    }

    private sealed class Types : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => new(InstallPlan.Everything("instance"), null, null, []);
    }
}

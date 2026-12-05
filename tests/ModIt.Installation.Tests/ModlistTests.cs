using System.IO.Compression;
using System.Text;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Modlists;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Installation.Tests;

/// <summary>
/// M5 exit criterion, simulated: two independent ModIt installations ("machines") with their own data folder and
/// game folder. A profile built on A is exported, imported on B, deployed, and must produce the same game folder.
/// </summary>
public sealed class ModlistTests : IDisposable
{
    private static readonly GameTypeDescriptor GameType = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "folder");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "modlist-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly SharedSource _source = new();

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private (ModItApp App, string GameDir) Machine(string name)
    {
        var gameDir = Path.Combine(_root, name, "game");
        Directory.CreateDirectory(gameDir);
        File.WriteAllText(Path.Combine(gameDir, "original.cfg"), "vanilla");
        var app = ModItApp.Open(Path.Combine(_root, name, "home"), PlatformFactory.CreateForCurrentOs(), services: new ModItServices { Sources = _source });
        app.AddGame(GameType, "Test Game", gameDir, "tg");
        return (app, gameDir);
    }

    private string LocalZip(string name, params (string, string)[] files)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(path, SharedSource.Zip(files));
        return path;
    }

    private (ModItApp A, string GameA, string ListPath, string LocalModPath) BuildOnA()
    {
        var (a, gameA) = Machine("A");
        a.CreateProfile("tg", "Party");
        a.InstallFromSource("tg", SharedSource.Id, "Team-Cool", addToProfile: "Party"); // pulls Team-Lib too
        var local = LocalZip("handmade.zip", ("handmade.txt", "made by hand"), ("original.cfg", "tweaked"));
        a.InstallMod("tg", local, "Handmade", "1");
        a.AddModToProfile("tg", "Party", "Handmade");
        a.SetModEnabled("tg", "Party", "Team-Lib", true);
        var listPath = Path.Combine(_root, "party.mwlist");
        a.Modlists.Export("tg", "Party", listPath, "Party night", author: "Friend A");
        return (a, gameA, listPath, local);
    }

    [Fact]
    public void ExportOnA_ImportOnB_ReproducesTheGameFolder()
    {
        var (a, gameA, listPath, localMod) = BuildOnA();
        a.Deploy("tg", "Party");

        var list = ModlistFile.Read(listPath);
        Assert.Equal(["Team-Lib", "Team-Cool", "Handmade"], list.Order!.AssetPriority);
        Assert.All(list.Mods, m => Assert.Equal(64, m.Files[0].Hashes.Sha256!.Length));
        Assert.Empty(list.Mods.Single(m => m.Key == "Handmade").Files[0].Sources); // local file: no source to cite
        Assert.Equal("Friend A", list.Authors.Single().Name);

        var (b, gameB) = Machine("B");
        var preview = b.Modlists.Preview(list);
        Assert.Equal("tg", preview.TargetGameId);
        Assert.Equal(ImportAvailability.Download, preview.Items.Single(i => i.Mod.Key == "Team-Cool").Availability);
        Assert.Equal(ImportAvailability.NeedsFile, preview.Items.Single(i => i.Mod.Key == "Handmade").Availability);
        Assert.Equal(1, preview.NeedsFileCount);

        var result = b.Modlists.Import(preview, "Party", new Dictionary<string, string> { ["Handmade"] = localMod });
        Assert.True(result.Complete, string.Join("; ", result.Items.Select(i => $"{i.Key}: {i.Outcome} {i.Detail}")));
        b.Deploy("tg", "Party");

        Assert.Equal(Snapshot.Of(gameA).Files, Snapshot.Of(gameB).Files);
        Assert.Equal("tweaked", File.ReadAllText(Path.Combine(gameB, "original.cfg")));
        Assert.Equal(["Team-Lib", "Team-Cool", "Handmade"], b.Library.ListProfileMods(b.ResolveProfile("tg", "Party").Id).Select(m => m.ModName));

        // B's profile now matches the list exactly; the history shows the import.
        Assert.True(b.Modlists.CompareWithProfile(list, "tg", "Party").Identical);
        Assert.Contains(b.Modlists.History(), h => h.Origin == "imported" && h.Revision == 1);
    }

    [Fact]
    public void StarterList_WithoutChecksums_InstallsTheNewestFiles_AndItsExportIsComplete()
    {
        var (b, _) = Machine("B");
        var starter = new Modlist
        {
            Id = Guid.NewGuid().ToString(),
            Name = "Planned list",
            Game = new ModlistGame { Id = "test.game:tg" },
            Mode = "flexible",
            Mods =
            [
                new ModlistMod
                {
                    Key = "Team-Cool",
                    Name = "Team-Cool",
                    Version = "latest",
                    VersionPolicy = "latest",
                    Files = [new ModlistFileEntry { FileName = "Team-Cool", Size = 0, Sources = [new System.Text.Json.Nodes.JsonObject { ["source"] = SharedSource.Id, ["package"] = "Team-Cool" }] }],
                },
            ],
        };
        Assert.Empty(ModlistFile.Validate(starter));
        var reread = ModlistFile.Parse(ModlistFile.ToBytes(starter));
        Assert.Null(reread.Mods[0].Files[0].Hashes.Sha256);

        var preview = b.Modlists.Preview(reread);
        Assert.Equal(ImportAvailability.Download, preview.Items.Single().Availability);
        var result = b.Modlists.Import(preview, "Planned");
        Assert.True(result.Complete, string.Join("; ", result.Items.Select(i => $"{i.Key}: {i.Outcome} {i.Detail}")));
        Assert.Equal("1.0.0", result.Items.Single().Version);

        // Exporting the installed profile gives the complete list: real version, size and SHA-256.
        var full = b.Modlists.Build("tg", "Planned", mode: "exact");
        var file = full.Mods.Single().Files[0];
        Assert.Equal("1.0.0", full.Mods.Single().Version);
        Assert.Equal(64, file.Hashes.Sha256!.Length);
        Assert.True(file.Size > 0);
        Assert.Empty(ModlistFile.Validate(full));
    }

    [Fact]
    public void StarterEntry_FileProvidedByHand_IsNotAccepted()
    {
        var (b, _) = Machine("B");
        var starter = new Modlist
        {
            Id = Guid.NewGuid().ToString(),
            Name = "Planned list",
            Game = new ModlistGame { Id = "test.game:tg" },
            Mode = "flexible",
            Mods =
            [
                new ModlistMod
                {
                    Key = "Elsewhere",
                    Name = "Elsewhere",
                    Version = "latest",
                    Files = [new ModlistFileEntry { FileName = "elsewhere.zip", Size = 0, Sources = [new System.Text.Json.Nodes.JsonObject { ["source"] = "not.installed", ["package"] = "Elsewhere" }] }],
                },
            ],
        };
        var local = LocalZip("elsewhere.zip", ("x.txt", "x"));
        var result = b.Modlists.Import(b.Modlists.Preview(starter), "Planned", new Dictionary<string, string> { ["Elsewhere"] = local });
        var item = result.Items.Single();
        Assert.Equal(ImportOutcome.Failed, item.Outcome);
        Assert.Contains("SHA-256", item.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ArchivesAlreadyInTheStore_AreReused_NotDownloaded()
    {
        var (a, _, listPath, local) = BuildOnA();
        var before = _source.Downloads;
        var preview = a.Modlists.Preview(ModlistFile.Read(listPath));
        Assert.All(preview.Items, i => Assert.Equal(ImportAvailability.InLibrary, i.Availability));
        var result = a.Modlists.Import(preview, "Party copy");
        Assert.True(result.Complete);
        Assert.Equal(before, _source.Downloads);
    }

    [Fact]
    public void ChangedFileAtTheSource_IsRejected_InExactMode()
    {
        var (_, _, listPath, local) = BuildOnA();
        _source.Republish("Team-Cool", "1.0.0", ("cool.txt", "silently replaced by someone"));
        var (b, _) = Machine("B");
        var result = b.Modlists.Import(b.Modlists.Preview(ModlistFile.Read(listPath)), "Party", new Dictionary<string, string> { ["Handmade"] = local });

        var cool = result.Items.Single(i => i.Key == "Team-Cool");
        Assert.Equal(ImportOutcome.Failed, cool.Outcome);
        Assert.Contains("SHA-256", cool.Detail, StringComparison.Ordinal);
        Assert.False(result.Complete);
    }

    [Fact]
    public void WrongManualFile_IsRejected_AndMissingOneIsSkipped()
    {
        var (_, _, listPath, _) = BuildOnA();
        var (b, _) = Machine("B");
        var preview = b.Modlists.Preview(ModlistFile.Read(listPath));

        var wrong = LocalZip("not-it.zip", ("handmade.txt", "different"));
        var withWrong = b.Modlists.Import(preview, "Try 1", new Dictionary<string, string> { ["Handmade"] = wrong });
        Assert.Equal(ImportOutcome.Failed, withWrong.Items.Single(i => i.Key == "Handmade").Outcome);

        var withNone = b.Modlists.Import(b.Modlists.Preview(ModlistFile.Read(listPath)), "Try 2");
        Assert.Equal(ImportOutcome.Skipped, withNone.Items.Single(i => i.Key == "Handmade").Outcome);
        Assert.Equal(ImportOutcome.Installed, withNone.Items.Single(i => i.Key == "Team-Cool").Outcome);
    }

    [Fact]
    public void ReExport_CreatesNextRevision_ChainedByHash()
    {
        var (a, _, listPath, _) = BuildOnA();
        var first = ModlistFile.Read(listPath);
        a.SetModEnabled("tg", "Party", "Handmade", false);
        var secondPath = Path.Combine(_root, "party-2.mwlist");
        var second = a.Modlists.Export("tg", "Party", secondPath);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(2, second.Revision);
        Assert.Equal(ModlistFile.Hash(first), second.PreviousRevisionHash);
        Assert.Equal("Party night", second.Name);
        var diff = ModlistDiffer.Diff(first, second);
        Assert.Contains(diff.Changes, c => c is { Key: "Handmade", Change: ModChange.EnabledChanged });
        Assert.Equal([1, 2], a.Modlists.History(first.Id).Select(h => h.Revision));
    }

    [Fact]
    public void Delete_RemovesTheModlistAndItsRevisions_ButNotProfilesModsOrFiles()
    {
        var (a, _, listPath, _) = BuildOnA();
        var list = ModlistFile.Read(listPath);
        a.Modlists.Export("tg", "Party", Path.Combine(_root, "party-2.mwlist"));
        var imported = a.Modlists.Import(a.Modlists.Preview(list), "From list");
        Assert.NotNull(a.Library.GetProfileModlistLink(a.ResolveProfile("tg", "From list").Id));
        var modsBefore = a.Library.ListProfileMods(a.ResolveProfile("tg", "Party").Id).Count;

        a.Modlists.Delete(list.Id);

        Assert.Empty(a.Modlists.History(list.Id));
        Assert.Null(a.Library.GetProfileModlistLink(a.ResolveProfile("tg", imported.ProfileName).Id)); // unlinked, still there
        Assert.Equal(modsBefore, a.Library.ListProfileMods(a.ResolveProfile("tg", "Party").Id).Count);
        Assert.True(File.Exists(listPath));
        Assert.Throws<ModItException>(() => a.Modlists.Delete(list.Id)); // already gone

        a.Modlists.Export("tg", "Party", Path.Combine(_root, "party-3.mwlist")); // the profile can be shared again
        Assert.NotEmpty(a.Modlists.History());
    }

    [Fact]
    public void ListForAGameNotAdded_CannotBeImported()
    {
        var (_, _, listPath, _) = BuildOnA();
        var lonely = ModItApp.Open(Path.Combine(_root, "C", "home"), PlatformFactory.CreateForCurrentOs(), services: new ModItServices { Sources = _source });
        var preview = lonely.Modlists.Preview(ModlistFile.Read(listPath));
        Assert.False(preview.CanImport);
        Assert.Contains("Add the game first", preview.GameProblem, StringComparison.Ordinal);
        Assert.Throws<ModItException>(() => lonely.Modlists.Import(preview, "x"));
    }

    /// <summary>One "internet" both machines download from.</summary>
    private sealed class SharedSource : IModSources
    {
        public const string Id = "test.source";
        private readonly Dictionary<(string, string), byte[]> _files = new()
        {
            [("Team-Lib", "2.0.0")] = Zip(("lib/lib.dll", "lib")),
            [("Team-Cool", "1.0.0")] = Zip(("cool.txt", "cool")),
        };

        public int Downloads { get; private set; }

        public static byte[] Zip(params (string Path, string Content)[] files)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, content) in files)
                {
                    using var s = zip.CreateEntry(path).Open();
                    s.Write(Encoding.UTF8.GetBytes(content));
                }
            }

            return ms.ToArray();
        }

        public void Republish(string id, string version, params (string, string)[] files) => _files[(id, version)] = Zip(files);

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) => [new ModSourceInfo(Id, "Shared", gameKey)];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => [];

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => packageId switch
        {
            "Team-Cool" => new PackageRelease("Team-Cool", "1.0.0", [new PackageDependency("Team-Lib", "2.0.0")], null),
            "Team-Lib" => new PackageRelease("Team-Lib", "2.0.0", [], null),
            _ => throw new ModItException($"'{packageId}' not found"),
        };

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            Downloads++;
            var path = Path.Combine(targetDirectory, $"{release.PackageId}-{release.Version}.zip");
            File.WriteAllBytes(path, _files[(release.PackageId, release.Version)]);
            return path;
        }

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

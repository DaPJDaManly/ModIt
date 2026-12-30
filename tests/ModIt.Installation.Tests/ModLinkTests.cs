using System.IO.Compression;
using System.Text;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Installation.Tests;

/// <summary>
/// Link Imports (mods added from a file or imported, tied to their page on a mod site by name) and each mod's known
/// dependencies, from the page's requirements or the release's dependencies.
/// </summary>
public sealed class ModLinkTests : IDisposable
{
    private static readonly GameTypeDescriptor GameType = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "folder");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "links-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly FakeSites _sites = new();

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private ModItApp App()
    {
        var gameDir = Path.Combine(_root, "game");
        Directory.CreateDirectory(gameDir);
        var app = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), services: new ModItServices { Sources = _sites });
        app.AddGame(GameType, "Test Game", gameDir, "tg");
        app.CreateProfile("tg", "Main");
        foreach (var name in new[] { "SkyUI 5.2", "Mystery Mod", "Twins", "SKSE" })
        {
            var zip = Path.Combine(_root, name + ".zip");
            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var s = archive.CreateEntry(name.Replace(' ', '_') + ".txt").Open();
                    s.Write(Encoding.UTF8.GetBytes(name));
                }

                File.WriteAllBytes(zip, ms.ToArray());
            }

            app.InstallMod("tg", zip, name, "1");
            app.AddModToProfile("tg", "Main", name);
        }

        return app;
    }

    [Theory]
    [InlineData("SkyUI 5.2", "skyui")]
    [InlineData("Immersive Armors (v8.1)", "immersive armors")]
    [InlineData("Better Bodies 3.2", "better bodies")]
    [InlineData("Tamriel_Data v10", "tamriel data")]
    [InlineData("Mod 2", "mod 2")] // a number that's the only thing after the name stays
    [InlineData("1.2", "12")]
    public void LinkName_IgnoresCasePunctuationBracketsAndATrailingVersion(string name, string expected) =>
        Assert.Equal(expected, ModItApp.LinkName(name));

    [Theory]
    [InlineData("1.1.0", "1.2.0", "1.2.0")]
    [InlineData("1.2.0", "1.2.0", null)]
    [InlineData("1.10.0", "1.9.0", null)] // numerically, not as text
    [InlineData("8.1+f300", "8.1", null)] // ModIt's file id after '+' isn't part of the version
    [InlineData("8.1+f300", "8.2", "8.2")]
    [InlineData("v1.0", "1.1", "1.1")]
    [InlineData("1.0", "", null)]
    public void Newer_IsTheSitesVersion_OnlyWhenItIsNewer(string installed, string latest, string? expected) =>
        Assert.Equal(expected, LooseVersion.Newer(installed, latest));

    [Theory]
    [InlineData("1.3.3", "1.3.4")]
    [InlineData("1.9", "1.10")]
    [InlineData("v2", "v3")]
    [InlineData("1.09", "1.10")]
    [InlineData("1.2.0+mc1.21", "1.2.1+mc1.21")]
    [InlineData("1.2.3-1.21.1", "1.2.4-1.21.1")]
    [InlineData("2.0-beta.1", "2.0-beta.2")]
    [InlineData("1.0.0-rc9", "1.0.0-rc10")]
    [InlineData("1.0-beta", "1.1-beta")]
    [InlineData("final", null)]
    public void NextUploadVersion_RaisesTheLastNumber(string last, string? expected) => Assert.Equal(expected, UploadVersions.Next(last));

    [Fact]
    public void Same_IgnoresALeadingVAndModItsFileId()
    {
        Assert.True(LooseVersion.Same("8.2+f400", "8.2"));
        Assert.True(LooseVersion.Same("v1.2.0", "1.2.0"));
        Assert.False(LooseVersion.Same("1.2.0", "1.2.1"));
    }

    [Fact]
    public void LinkImports_LinksModsWithOneSameNamedModOnTheSite_AndExplainsTheRest()
    {
        var app = App();
        Assert.Equal(["SkyUI 5.2", "Mystery Mod", "Twins", "SKSE"], app.UnlinkedMods("tg", "Main"));

        var report = app.LinkImports("tg", "Main");

        Assert.Equal(["SkyUI 5.2", "SKSE"], report.Linked.Select(l => l.Mod));
        Assert.Equal("SkyUI-12604", report.Linked[0].PackageId);
        Assert.Equal(FakeSites.Browse, report.Linked[0].Source);
        Assert.Contains("No mod with that name", report.NotLinked.Single(n => n.Mod == "Mystery Mod").Problem, StringComparison.Ordinal);
        Assert.Contains("2 mods", report.NotLinked.Single(n => n.Mod == "Twins").Problem, StringComparison.Ordinal);
        Assert.Equal(["Mystery Mod", "Twins"], app.UnlinkedMods("tg", "Main"));

        // The linked mod now shows its page (even from a site ModIt can only browse); its files are the same.
        var info = app.InstalledPackages("tg", "Main");
        Assert.Equal("SkyUI", info["SkyUI 5.2"].Package.Name);
        Assert.False(app.CanChangeVersion("tg", "Main", "SkyUI 5.2")); // browse-only: versions can't be installed from there
        Assert.Equal("1", app.Library.ListProfileMods(app.ResolveProfile("tg", "Main").Id).Single(m => m.ModName == "SkyUI 5.2").Version);

        // Linking again finds nothing new to link.
        var again = app.LinkImports("tg", "Main");
        Assert.Empty(again.Linked);
        Assert.Equal(2, again.NotLinked.Count);
    }

    [Fact]
    public void Dependencies_ComeFromThePagesRequirements_AndShowWhatTheModlistHas()
    {
        var app = App();
        var unlinked = app.ModDependencies("tg", "Main", "SkyUI 5.2");
        Assert.False(unlinked.Known);
        Assert.Contains("Link Imports", unlinked.Detail, StringComparison.Ordinal);

        app.LinkImports("tg", "Main");
        var deps = app.ModDependencies("tg", "Main", "SkyUI 5.2");

        Assert.True(deps.Known);
        Assert.Equal("SkyUI 5.2", deps.Mod);
        Assert.Equal(["SKSE", "Address Library", "Web Tool"], deps.Items.Select(d => d.Name));
        Assert.True(deps.Items[0].InProfile); // linked to the same package
        Assert.False(deps.Items[1].InProfile);
        Assert.Equal("https://example.org/tool", deps.Items[2].Url);
        Assert.False(deps.CanInstall); // browse-only site
    }

    [Fact]
    public void WithoutPageRequirements_TheReleasesDependenciesAreListed_AndCanBeInstalled()
    {
        var app = App();
        var deps = app.PackageDependencies("tg", "Main", FakeSites.Installable, "Team-Cool", null);

        Assert.True(deps.Known);
        Assert.True(deps.CanInstall);
        Assert.Equal(FakeSites.Installable, deps.Source);
        var lib = Assert.Single(deps.Items);
        Assert.Equal("Team-Lib", lib.PackageId);
        Assert.Equal("2.0.0", lib.Version);
        Assert.False(lib.InProfile);

        // A browse-only site with no requirements on its pages: unknown, not "nothing".
        var unknown = app.PackageDependencies("tg", null, FakeSites.Browse, "Bare-1", null);
        Assert.False(unknown.Known);
    }

    /// <summary>Two sites: one ModIt can only browse (with requirements on its pages), one it installs from (with release dependencies).</summary>
    private sealed class FakeSites : IModSources
    {
        public const string Browse = "test.browse";
        public const string Installable = "test.install";

        private static SourcePackage Package(string id, string name) => new(id, name, "someone", null, "1.0", 10, [], false, false, $"https://example.org/{id}");

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) =>
            [new ModSourceInfo(Browse, "Browse Site", gameKey) { BrowseOnly = true }, new ModSourceInfo(Installable, "Install Site", gameKey)];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            if (sourcePluginId != Browse)
            {
                return [];
            }

            return query switch
            {
                "skyui" => [Package("SkyUI-12604", "SkyUI"), Package("SkyUI-Patch-1", "SkyUI Patch")],
                "twins" => [Package("Twins-1", "Twins"), Package("Twins-2", "Twins!")],
                "skse" => [Package("SKSE-30379", "SKSE")],
                _ => [],
            };
        }

        public IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken) =>
            sourcePluginId != Browse ? [] : packageIds.Select(id => id switch
            {
                "SkyUI-12604" => Package(id, "SkyUI") with
                {
                    Requirements =
                    [
                        new ModRequirement("SKSE", "SKSE-30379", "https://example.org/SKSE-30379", null),
                        new ModRequirement("Address Library", "Address-Library-32444", null, "For the newest game version"),
                        new ModRequirement("Web Tool", null, "https://example.org/tool", null),
                    ],
                },
                "SKSE-30379" => Package(id, "SKSE") with { Requirements = [] },
                _ => Package(id, id),
            }).ToList();

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            packageId == "Team-Cool" ? new PackageRelease("Team-Cool", "1.0.0", [new PackageDependency("Team-Lib", "2.0.0")], null) : throw new ModItException("not found");

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            throw new NotSupportedException();

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

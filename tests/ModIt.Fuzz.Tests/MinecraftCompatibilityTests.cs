using System.IO.Compression;
using ModIt.Game.Minecraft;
using ModIt.Plugins.Protocol;

namespace ModIt.Fuzz.Tests;

/// <summary>
/// The Minecraft plugin's pre-deploy check: requirements, incompatibilities, wrong loader and wrong Minecraft version,
/// read from the metadata each mod jar carries (shapes copied from real Fabric, Quilt, NeoForge and Forge mods).
/// </summary>
public sealed class MinecraftCompatibilityTests
{
    private static MinecraftGame.JarInfo Jar(string file, string entry, string text, params string[] bundled) =>
        MinecraftGame.ReadJar(file, new Dictionary<string, string> { [entry] = text }, bundled);

    private static MinecraftGame.JarInfo NeoMod(string file, string id, string name, string version, string deps = "", string mcRange = "[1.21.1,1.21.2)") =>
        Jar(file, "META-INF/neoforge.mods.toml", $$"""
            modLoader="javafml"
            loaderVersion="[4,)"
            license="MIT"
            [[mods]]
            modId="{{id}}"
            version="{{version}}"
            displayName="{{name}}"
            description='''
            A mod. [[mods]] inside a description must not confuse the reader.
            '''
            [[dependencies.{{id}}]]
                modId="neoforge"
                type="required"
                versionRange="[21.1,)"
                ordering="NONE"
                side="BOTH"
            [[dependencies.{{id}}]]
                modId="minecraft"
                type="required"
                versionRange="{{mcRange}}"
                ordering="NONE"
                side="BOTH"
            {{deps}}
            """);

    [Fact]
    public void MissingRequiredMods_AreFound_WithWhoNeedsThem()
    {
        var jars = new[]
        {
            NeoMod("sodiumdynamiclights-neoforge-1.0.10-1.21.1.jar", "sodiumdynamiclights", "Sodium Dynamic Lights", "1.0.10", """
                [[dependencies.sodiumdynamiclights]]
                    modId="reeses_sodium_options"
                    type="required"
                    versionRange="[1.8,)"
                    side="CLIENT"
                [[dependencies.sodiumdynamiclights]]
                    modId="some_server_thing"
                    type="required"
                    side="SERVER"
                [[dependencies.sodiumdynamiclights]]
                    modId="optional_thing"
                    type="optional"
                """),
        };

        var problems = MinecraftGame.Check(jars, "neoforge", "1.21.1");
        var missing = Assert.Single(problems);
        Assert.Equal(("error", "missing-mod", "reeses_sodium_options"), (missing.Severity, missing.Code, missing.ModId));
        Assert.Contains("Sodium Dynamic Lights", missing.Message, StringComparison.Ordinal);

        // With it present, nothing is reported.
        var withIt = jars.Append(NeoMod("reeses-sodium-options-neoforge-1.8.3.jar", "reeses_sodium_options", "Reese's Sodium Options", "1.8.3")).ToList();
        Assert.Empty(MinecraftGame.Check(withIt, "neoforge", "1.21.1"));
    }

    /// <summary>A mod that needs a newer mod loader than the modlist has is reported, with a button to the settings.</summary>
    [Fact]
    public void ModNeedingAnotherLoaderVersion_IsReported_WithAWayToChangeIt()
    {
        var needsNew = Jar("sodium-fabric-0.6.5.jar", "fabric.mod.json", """
            { "schemaVersion": 1, "id": "sodium", "version": "0.6.5", "name": "Sodium",
              "depends": { "fabricloader": ">=0.16.0", "minecraft": "1.21.1" } }
            """);
        var problem = Assert.Single(MinecraftGame.Check([needsNew], "fabric", "1.21.1", loaderVersion: "0.15.11"));
        Assert.Equal(("error", "wrong-loader-version"), (problem.Severity, problem.Code));
        Assert.Equal("Sodium needs Fabric Loader 0.16.0 or newer, but this modlist has Fabric Loader 0.15.11.", problem.Message);
        Assert.Equal("settings", problem.Actions[0].Kind);

        // A fitting version, or one not known yet (nothing to compare with): no problem.
        Assert.Empty(MinecraftGame.Check([needsNew], "fabric", "1.21.1", loaderVersion: "0.16.9"));
        Assert.Empty(MinecraftGame.Check([needsNew], "fabric", "1.21.1"));

        // NeoForge mods name "neoforge" with a Maven range.
        var neo = NeoMod("create-6.0.jar", "create", "Create", "6.0");
        Assert.Equal("wrong-loader-version", Assert.Single(MinecraftGame.Check([neo], "neoforge", "1.21.1", loaderVersion: "21.0.167")).Code);
        Assert.Empty(MinecraftGame.Check([neo], "neoforge", "1.21.1", loaderVersion: "21.1.77"));
    }

    [Theory]
    [InlineData("fabric", "[12:00:01] [main/INFO]: Loading Minecraft 1.21.1 with Fabric Loader 0.16.9", "0.16.9")]
    [InlineData("quilt", "[main/INFO]: Loading Minecraft 1.20.1 with Quilt Loader 0.26.4-beta.1", "0.26.4-beta.1")]
    [InlineData("neoforge", "[main/INFO] [cpw.mods.modlauncher.Launcher/MODLAUNCHER]: ModLauncher running: args [--fml.neoForgeVersion, 21.1.77, --fml.fmlVersion, 4.0.24]", "21.1.77")]
    [InlineData("forge", "ModLauncher running: args [--launchTarget, forgeclient, --fml.forgeVersion, 47.3.0, --fml.mcVersion, 1.20.1]", "47.3.0")]
    [InlineData("fabric", "[main/INFO]: Loading Minecraft 1.21.1 with Quilt Loader 0.26.0", null)]
    public void LoaderVersion_IsReadFromTheGameLog(string loader, string log, string? expected) =>
        Assert.Equal(expected, MinecraftGame.LoaderVersionInLog(log, loader));

    [Fact]
    public void WrongLoader_WrongMinecraft_Incompatible_Duplicate_AndTooOldDependency_AreReported()
    {
        var fabricOnly = Jar("sodium-fabric-0.6.0+mc1.21.1.jar", "fabric.mod.json", """
            { "schemaVersion": 1, "id": "sodium", "name": "Sodium", "version": "0.6.0", "depends": { "minecraft": "~1.21.1" } }
            """);
        var oldMc = NeoMod("oldmod-1.20.1.jar", "oldmod", "Old Mod", "2.0", mcRange: "[1.20.1,1.20.2)");
        var breaker = NeoMod("optifine-like.jar", "shinyrender", "Shiny Render", "1.0", """
            [[dependencies.shinyrender]]
                modId="embeddium"
                type="incompatible"
                reason="Both replace the renderer"
            """);
        var embeddium = NeoMod("embeddium-1.0.jar", "embeddium", "Embeddium", "1.0");
        var embeddiumCopy = NeoMod("embeddium-1.1.jar", "embeddium", "Embeddium", "1.1");
        var needsNewLib = NeoMod("needy.jar", "needy", "Needy", "1.0", """
            [[dependencies.needy]]
                modId="geckolib"
                type="required"
                versionRange="[4.5,)"
            """);
        var oldLib = NeoMod("geckolib-4.2.jar", "geckolib", "GeckoLib", "4.2.0");

        var problems = MinecraftGame.Check([fabricOnly, oldMc, breaker, embeddium, embeddiumCopy, needsNewLib, oldLib], "neoforge", "1.21.1");
        Assert.Contains(problems, p => p is { Code: "wrong-loader", Severity: "error" } && p.Message.Contains("Sodium", StringComparison.Ordinal) && p.Message.Contains("Fabric", StringComparison.Ordinal));
        Assert.Contains(problems, p => p is { Code: "wrong-minecraft", Severity: "error", Message: "Old Mod is made for a different Minecraft version." } && p.Details!.Contains("1.20.1 or newer but older than 1.20.2", StringComparison.Ordinal) && p.Details.Contains("oldmod-1.20.1.jar", StringComparison.Ordinal));
        Assert.Contains(problems, p => p is { Code: "incompatible", Severity: "error" } && p.Message.Contains("Shiny Render", StringComparison.Ordinal) && p.Message.Contains("Embeddium", StringComparison.Ordinal));
        Assert.Contains(problems, p => p is { Code: "duplicate-mod", Severity: "error", Message: "Embeddium is in the profile 2 times; keep only one." } && p.Details!.Contains("embeddium-1.0.jar", StringComparison.Ordinal) && p.Details.Contains("embeddium-1.1.jar", StringComparison.Ordinal));
        Assert.Contains(problems, p => p is { Code: "wrong-version", Severity: "error" } && p.Message.Contains("GeckoLib", StringComparison.Ordinal) && p.Message.Contains("4.2.0", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Code == "missing-mod");
    }

    [Fact]
    public void Fabric_Provides_BundledJars_AndConnector_AreRespected()
    {
        var api = Jar("fabric-api-0.110.0+1.21.1.jar", "fabric.mod.json", """
            { "schemaVersion": 1, "id": "fabric-api", "name": "Fabric API", "version": "0.110.0+1.21.1", "depends": { "fabricloader": ">=0.16" } }
            """, "META-INF/jars/fabric-networking-api-v1-4.3.0+56ec7ac6d1.jar", "META-INF/jars/fabric-api-base-0.4.42+6573ed8c19.jar");
        var mod = Jar("cool-fabric.jar", "fabric.mod.json", """
            { "schemaVersion": 1, "id": "cool", "name": "Cool", "version": "1.0",
              "depends": { "fabric-networking-api-v1": "*", "fabric": "*", "minecraft": ["1.21", "1.21.1"], "java": ">=21" },
              "breaks": { "badmod": "<2.0" }, "provides": ["cool_alias"] }
            """);
        var badNew = Jar("badmod.jar", "fabric.mod.json", """{ "schemaVersion": 1, "id": "badmod", "name": "Bad Mod", "version": "2.1" }""");
        Assert.Equal("", string.Join(" | ", MinecraftGame.Check([api, mod, badNew], "fabric", "1.21.1").Select(p => p.Message))); // breaks only below 2.0

        var badOld = Jar("badmod.jar", "fabric.mod.json", """{ "schemaVersion": 1, "id": "badmod", "name": "Bad Mod", "version": "1.5" }""");
        Assert.Contains(MinecraftGame.Check([api, mod, badOld], "fabric", "1.21.1"), p => p.Code == "incompatible");

        // Quilt runs Fabric mods; NeoForge does too with Sinytra Connector installed.
        Assert.Empty(MinecraftGame.Check([api, mod], "quilt", "1.21.1"));
        Assert.Contains(MinecraftGame.Check([api, mod], "neoforge", "1.21.1"), p => p.Code == "wrong-loader");
        var connector = NeoMod("connector.jar", "connectormod", "Sinytra Connector", "2.0.0");
        Assert.DoesNotContain(MinecraftGame.Check([api, mod, connector], "neoforge", "1.21.1"), p => p.Code == "wrong-loader");

        // A multi-loader jar uses the description for the instance's loader.
        var both = MinecraftGame.ReadJar("collective.jar", new Dictionary<string, string>
        {
            ["fabric.mod.json"] = """{ "schemaVersion": 1, "id": "collective", "version": "8.0", "depends": { "minecraft": "1.21.1" } }""",
            ["META-INF/neoforge.mods.toml"] = "modLoader=\"javafml\"\n[[mods]] #mandatory\nmodId=\"collective\"\nversion=\"8.0\"\n",
        }, []);
        Assert.Empty(MinecraftGame.Check([both], "neoforge", "1.21.1"));
        Assert.Empty(MinecraftGame.Check([both], "fabric", "1.21.1"));
    }

    [Theory]
    [InlineData("1.21.1", "[1.21.1,1.21.2)", "neoforge", true)]
    [InlineData("1.21.1", "[1.21,1.21.1]", "neoforge", true)]
    [InlineData("1.21.1", "[1.20.1,1.20.2)", "neoforge", false)]
    [InlineData("1.21.1", "[1.21.1]", "forge", true)]
    [InlineData("1.21.1", "[1.20,1.21),[1.21.1,)", "forge", true)]
    [InlineData("1.21.1", "1.20.1", "forge", true)] // a bare Maven version is only a recommendation
    [InlineData("1.21.1", "~1.21.1", "fabric", true)]
    [InlineData("1.21.1", "~1.21", "fabric", true)]
    [InlineData("1.22", "~1.21", "fabric", false)]
    [InlineData("1.21.1", "1.21.x", "fabric", true)]
    [InlineData("1.21.10", "1.21.x", "fabric", true)]
    [InlineData("1.20.6", "1.21.x", "fabric", false)]
    [InlineData("1.21.1", ">=1.21 <=1.21.1", "fabric", true)]
    [InlineData("1.21.3", ">=1.21 <=1.21.1", "fabric", false)]
    [InlineData("1.21.1", ">=1.21.2-beta.1", "fabric", false)]
    [InlineData("1.21.1", "1.20.1 || 1.21.1", "fabric", true)]
    [InlineData("1.21.1", "*", "fabric", true)]
    public void VersionRanges(string version, string range, string loader, bool expected) =>
        Assert.Equal(expected, MinecraftGame.Satisfies(version, range, loader));

    /// <summary>Cases from a real NeoForge 1.21.1 crash report and the mods in that instance.</summary>
    [Fact]
    public void RealWorldCases_MatchWhatNeoForgeDoes()
    {
        // "Mod nostalgic_tweaks only supports sodium 0.6 or above, and below 0.7-alpha. Currently, sodium is 0.8.13+mc1.21.1"
        var tweaks = NeoMod("NostalgicTweaks-mc1.21.1-NeoForge-2.0.0-beta.922.jar", "nostalgic_tweaks", "Nostalgic Tweaks", "2.0.0-beta.922", """
            [[dependencies.nostalgic_tweaks]]
                modId="sodium"
                type="optional"
                versionRange="[0.6,0.7-alpha)"
            """);
        var sodium = NeoMod("sodium-neoforge-0.8.13+mc1.21.1.jar", "sodium", "Sodium", "0.8.13+mc1.21.1");
        Assert.Contains(MinecraftGame.Check([tweaks, sodium], "neoforge", "1.21.1"), p => p is { Code: "wrong-version", Severity: "error" } && p.Message.Contains("Nostalgic Tweaks", StringComparison.Ordinal));
        Assert.Empty(MinecraftGame.Check([tweaks], "neoforge", "1.21.1")); // optional and absent: fine

        // "File Structory_Towers_26.2_v1.0.17.jar is not a valid mod file: Missing ModLoader"
        var structory = Jar("Structory_Towers_26.2_v1.0.17.jar", "META-INF/neoforge.mods.toml", "license=\"x\"\n[[mods]]\n    modId=\"structory_towers\"\n    version=\"1.0.17\"\n");
        Assert.Equal("invalid-mod", Assert.Single(MinecraftGame.Check([structory], "neoforge", "1.21.1")).Code);

        // Mods built for 1.21.1 that declare "[1.21,1.21.1)" still load on 1.21.1 (NeoForge didn't object).
        Assert.Empty(MinecraftGame.Check([NeoMod("NaturesCompass-1.21.1-3.4.0-neoforge.jar", "naturescompass", "Nature's Compass", "1.21.1-3.4.0", mcRange: "[1.21,1.21.1)")], "neoforge", "1.21.1"));

        // Kotlin for Forge and Sinytra Connector have no mod description of their own; their file names count.
        var needsKotlin = NeoMod("create_jetpack-forge-5.2.1.jar", "create_jetpack", "Create Jetpack", "5.2.1", """
            [[dependencies.create_jetpack]]
                modId="kotlinforforge"
                type="required"
            """);
        var kff = MinecraftGame.ReadJar("kotlinforforge-5.13.0-all.jar", new Dictionary<string, string>(), ["META-INF/jarjar/thedarkcolour.kffmod-5.13.0.jar"]);
        Assert.Equal("missing-mod", Assert.Single(MinecraftGame.Check([needsKotlin], "neoforge", "1.21.1")).Code);
        Assert.Empty(MinecraftGame.Check([needsKotlin, kff], "neoforge", "1.21.1"));
        var fabricMod = Jar("antique-atlas-3.1.2+1.21.jar", "fabric.mod.json", """{ "schemaVersion": 1, "id": "antique_atlas", "version": "3.1.2", "depends": { "connector": "*" } }""");
        var connector = MinecraftGame.ReadJar("connector-2.0.0-beta.17+1.21.1-full.jar", new Dictionary<string, string>(), []);
        Assert.Empty(MinecraftGame.Check([fabricMod, connector], "neoforge", "1.21.1"));
    }

    /// <summary>Each problem comes with fixes naming the ModIt mods involved; the suggested one is first.</summary>
    [Fact]
    public void Problems_ComeWithFixes()
    {
        var a = NeoMod("yacl-3.7.0.jar", "yacl", "YetAnotherConfigLib", "3.7.0");
        var b = NeoMod("yacl-3.8.2.jar", "yacl", "YetAnotherConfigLib", "3.8.2");
        var tweaks = NeoMod("tweaks.jar", "nostalgic_tweaks", "Nostalgic Tweaks", "2.0", """
            [[dependencies.nostalgic_tweaks]]
                modId="sodium"
                type="optional"
                versionRange="[0.6,0.7-alpha)"
            """);
        var sodium = NeoMod("sodium.jar", "sodium", "Sodium", "0.8.13");
        var needy = NeoMod("sodiumoptionsapi.jar", "sodiumoptionsapi", "Sodium Options API", "1.0", """
            [[dependencies.sodiumoptionsapi]]
                modId="reeses_sodium_options"
                type="required"
            """);
        var mods = new Dictionary<string, string>
        {
            ["yacl-3.7.0.jar"] = "yacl-old", ["yacl-3.8.2.jar"] = "yacl", ["tweaks.jar"] = "nostalgic-tweaks", ["sodium.jar"] = "sodium", ["sodiumoptionsapi.jar"] = "sodium-options-api",
        };

        var problems = MinecraftGame.Check([a, b, tweaks, sodium, needy], "neoforge", "1.21.1", mods);

        var dup = Assert.Single(problems, p => p.Code == "duplicate-mod");
        Assert.Equal([("Keep 3.8.2", "yacl-old"), ("Keep 3.7.0", "yacl")], dup.Actions.Select(x => (x.Label, Assert.Single(x.Mods)))); // newest suggested
        Assert.All(dup.Actions, x => Assert.Equal("remove", x.Kind));

        var version = Assert.Single(problems, p => p.Code == "wrong-version");
        Assert.Equal(("change-version", "Change Sodium version", "sodium", "[0.6,0.7-alpha)"), (version.Actions[0].Kind, version.Actions[0].Label, version.Actions[0].Mods[0], version.Actions[0].Range));
        Assert.Contains(version.Actions, x => x is { Kind: "remove", Label: "Remove Nostalgic Tweaks" } && x.Mods[0] == "nostalgic-tweaks");
        Assert.Contains(version.Actions, x => x is { Kind: "remove", Label: "Remove Sodium" });

        var missing = Assert.Single(problems, p => p.Code == "missing-mod");
        Assert.Equal(("install", "Download reeses_sodium_options", "reeses_sodium_options"), (missing.Actions[0].Kind, missing.Actions[0].Label, missing.Actions[0].ModId));
        Assert.Equal("sodium-options-api", missing.Actions[1].Mods[0]);
        Assert.All(problems.SelectMany(p => p.Actions), x => Assert.InRange(x.Label.Length, 1, 60));
    }

    [Theory]
    [InlineData("1.21.1-3.16.4", "1.21.1-3.16", 1)]
    [InlineData("1.21.1-3.16.4", "1.21.1-3.17", -1)]
    [InlineData("1.21.1-3.8.5", "1.21-3.2.3", 1)]
    [InlineData("1.21.1-93-NEOFORGE", "1.21-87", 1)]
    [InlineData("0.8.13+mc1.21.1", "0.7-alpha", 1)]
    [InlineData("0.7-alpha", "0.7", -1)]
    [InlineData("0.7-beta", "0.7-alpha", 1)]
    [InlineData("1.21", "1.21.0", 0)]
    [InlineData("1.21.10", "1.21.9", 1)]
    [InlineData("2.0.0-beta.922", "2.0.0-beta.95", 1)]
    [InlineData("3.7.0+1.21.1-neoforge", "3.8.1", -1)]
    public void VersionOrder(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(MinecraftGame.CompareVersions(a, b)));

    /// <summary>
    /// From a real crash: "Mod sodium is incompatible with veil below 4.3.3. Currently, veil is 4.3.2", where Veil is
    /// bundled inside Sable. Bundled mods count, with their own versions; the fix updates the mod that includes them.
    /// </summary>
    [Fact]
    public void BundledMods_AreChecked_AndFixedThroughTheModThatIncludesThem()
    {
        var sodium = MinecraftGame.ReadJar("sodium-neoforge-0.8.14.jar", new Dictionary<string, string>
        {
            ["META-INF/neoforge.mods.toml"] = """
                modLoader = "javafml"
                [[mods]]
                modId = "sodium"
                version = "0.8.14"
                displayName = "Sodium"
                [[dependencies.sodium]]
                modId = "veil"
                type = "incompatible"
                reason = "This version of Veil is incompatible with this version of Sodium. Please update Veil and/or the mod that includes it, such as Sable or Create Aeronautics."
                versionRange = "(,4.3.3)"
                """,
        }, ["META-INF/jarjar/net.caffeinemc.sodium-neoforge-0.8.14-mod.jar"], new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            // Sodium wraps its real mod in a bundled jar with the same description: checked once, not twice.
            ["META-INF/jarjar/net.caffeinemc.sodium-neoforge-0.8.14-mod.jar"] = new Dictionary<string, string>
            {
                ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"sodium\"\nversion = \"0.8.14\"\n[[dependencies.sodium]]\nmodId = \"veil\"\ntype = \"incompatible\"\nversionRange = \"(,4.3.3)\"\n",
            },
        });
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> SableBundles(string veil) => new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["META-INF/jarjar/veil-neoforge-1.21.1-" + veil + ".jar"] = new Dictionary<string, string>
            {
                ["META-INF/neoforge.mods.toml"] = $"modLoader = \"javafml\"\n[[mods]]\nmodId = \"veil\"\nversion = \"{veil}\"\ndisplayName = \"Veil\"\n",
                ["fabric.mod.json"] = """{ "schemaVersion": 1, "id": "veil", "version": "0", "depends": { "fabric-thing": "*" } }""", // ignored on NeoForge
            },
        };
        var sable = MinecraftGame.ReadJar("sable-neoforge-1.21.1-2.0.6.jar",
            new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"sable\"\nversion = \"2.0.6\"\ndisplayName = \"Sable\"\n" },
            ["META-INF/jarjar/veil-neoforge-1.21.1-4.3.2.jar"], SableBundles("4.3.2"));
        var mods = new Dictionary<string, string> { ["sodium-neoforge-0.8.14.jar"] = "sodium", ["sable-neoforge-1.21.1-2.0.6.jar"] = "sable" };

        var problem = Assert.Single(MinecraftGame.Check([sodium, sable], "neoforge", "1.21.1", mods));
        Assert.Equal("incompatible", problem.Code);
        Assert.Equal("Sodium doesn't work with Veil older than 4.3.3, and Sable includes Veil 4.3.2.", problem.Message); // short and plain
        Assert.Contains("Veil 4.3.2 (bundled inside Sable, sable-neoforge-1.21.1-2.0.6.jar)", problem.Details, StringComparison.Ordinal);
        Assert.Contains("Please update Veil", problem.Details, StringComparison.Ordinal); // the mod's own reason, in the details
        var fix = problem.Actions[0];
        Assert.Equal(("change-version", "Change Sable version", "sable", "veil", "not (,4.3.3)"), (fix.Kind, fix.Label, fix.Mods[0], fix.ModId, fix.Range));
        Assert.Contains(problem.Actions, a => a is { Kind: "remove", Label: "Remove Sable" });
        var other = Assert.Single(problem.Actions, a => a.Label == "Change Sodium version");
        Assert.Equal(("sodium", "sodium", "works with veil 4.3.2"), (other.Mods[0], other.ModId, other.Range));

        // "works with veil 4.3.2": a Sodium whose own description doesn't declare that Veil incompatible.
        string SodiumToml(string range) => $"modLoader = \"javafml\"\n[[mods]]\nmodId = \"sodium\"\nversion = \"0.8\"\n[[dependencies.sodium]]\nmodId = \"veil\"\ntype = \"incompatible\"\nversionRange = \"{range}\"\n";
        Assert.False(MinecraftGame.WorksWith(new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = SodiumToml("(,4.3.3)") }, "sodium", "veil", "4.3.2", "neoforge"));
        Assert.True(MinecraftGame.WorksWith(new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = SodiumToml("(,4.3.0)") }, "sodium", "veil", "4.3.2", "neoforge"));
        Assert.True(MinecraftGame.WorksWith(new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"sodium\"\nversion = \"0.6\"\n" }, "sodium", "veil", "4.3.2", "neoforge"));

        // A Sable that bundles Veil 4.3.3 is fine.
        var newer = MinecraftGame.ReadJar("sable-2.0.7.jar", new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"sable\"\nversion = \"2.0.7\"\n" },
            [], SableBundles("4.3.3"));
        Assert.Empty(MinecraftGame.Check([sodium, newer], "neoforge", "1.21.1"));

        // Recommending a Sable: the version of the Veil bundled in each candidate decides ("!/" entries from the site).
        var candidate = new Dictionary<string, string>
        {
            ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"sable\"\nversion = \"2.0.7\"\n",
            ["META-INF/jarjar/veil-neoforge-1.21.1-4.3.3.jar!/META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"veil\"\nversion = \"4.3.3\"\n",
        };
        Assert.Equal("4.3.3", MinecraftGame.JarVersion(candidate, "veil", "neoforge"));
        Assert.Equal("2.0.7", MinecraftGame.JarVersion(candidate, "sable", "neoforge"));
    }

    /// <summary>A mod bundled two levels deep (Night Config inside Greenhouse Config TOML inside Brewin' and Chewin') is present.</summary>
    [Fact]
    public void DeeperBundledJars_CountAsPresent()
    {
        var brewin = MinecraftGame.ReadJar("BrewinAndChewin.jar",
            new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"brewinandchewin\"\nversion = \"4.5.0\"\n" },
            ["META-INF/jarjar/greenhouseconfig_toml-1.1.0.jar", "META-INF/jarjar/greenhouseconfig_night_config-1.1.0.jar"],
            new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["META-INF/jarjar/greenhouseconfig_toml-1.1.0.jar"] = new Dictionary<string, string>
                {
                    ["META-INF/neoforge.mods.toml"] = "modLoader = \"javafml\"\n[[mods]]\nmodId = \"greenhouseconfig_toml\"\nversion = \"1.1.0\"\n[[dependencies.greenhouseconfig_toml]]\nmodId = \"greenhouseconfig_night_config\"\ntype = \"required\"\n",
                },
            });
        Assert.Empty(MinecraftGame.Check([brewin], "neoforge", "1.21.1"));
    }

    [Theory]
    [InlineData("mc1.21.1-0.6.0-neoforge", "0.6.0")]
    [InlineData("0.6.0+mc1.21.1", "0.6.0")]
    [InlineData("3.8.2+1.21.1-neoforge", "3.8.2")]
    [InlineData("neoforge-1.21.1-1.0.10", "1.0.10")]
    [InlineData("1.21.1-3.16.4", "3.16.4")]
    [InlineData("2.0.0-beta.922", "2.0.0-beta.922")]
    public void SiteVersions_AreReadWithoutGameVersionAndLoader(string site, string core) =>
        Assert.Equal(core, MinecraftGame.SiteVersionCore(site, "1.21.1"));

    /// <summary>The recommended version: the newest on the mod site that meets what the other mod needs.</summary>
    [Fact]
    public void RecommendedVersion_IsTheNewestThatFits()
    {
        // Nostalgic Tweaks needs Sodium [0.6,0.7-alpha); Modrinth lists Sodium as "mc1.21.1-<version>-neoforge".
        string[] sodium = ["mc1.21.1-0.8.13-neoforge", "mc1.21.1-0.7.0-neoforge", "mc1.21.1-0.6.13-neoforge", "mc1.21.1-0.6.0-neoforge"];
        Assert.Equal("mc1.21.1-0.6.13-neoforge", MinecraftGame.Recommend("[0.6,0.7-alpha)", sodium, "neoforge", "1.21.1"));

        // A range that includes the Minecraft version, as Iron's Spellbooks writes it.
        Assert.Equal("1.21.1-3.16.4", MinecraftGame.Recommend("[1.21.1-3.16,1.21.1-3.17)", ["1.21.1-3.17.0", "1.21.1-3.16.4", "1.21.1-3.15.0"], "neoforge", "1.21.1"));
        Assert.Equal("3.8.2+1.21.1-fabric", MinecraftGame.Recommend(">=3.8.1", ["3.8.2+1.21.1-fabric", "3.7.0+1.21.1-fabric"], "fabric", "1.21.1"));

        // "not …": the newest that isn't in a range a mod breaks with.
        Assert.Equal("2.1", MinecraftGame.Recommend("not <2.0", ["2.1", "1.5"], "fabric", "1.21.1"));
        Assert.Null(MinecraftGame.Recommend("[0.6,0.7-alpha)", ["mc1.21.1-0.8.13-neoforge"], "neoforge", "1.21.1"));
        Assert.Equal("mc1.21.1-0.8.13-neoforge", MinecraftGame.Recommend(null, sodium, "neoforge", "1.21.1")); // nothing specific needed: newest
    }

    /// <summary>The orderings from Maven's own ComparableVersion tests: each list is strictly increasing.</summary>
    [Theory]
    [InlineData("1-alpha2snapshot", "1-alpha2", "1-alpha-123", "1-beta-2", "1-beta123", "1-m2", "1-m11", "1-rc", "1-cr2", "1-rc123", "1-SNAPSHOT", "1", "1-sp", "1-sp2", "1-sp123", "1-abc", "1-def", "1-pom-1", "1-1-snapshot", "1-1", "1-2", "1-123")]
    [InlineData("2.0", "2-1", "2.0.a", "2.0.0.a", "2.0.2", "2.0.123", "2.1.0", "2.1-a", "2.1b", "2.1-c", "2.1-1", "2.1.0.1", "2.2", "2.123", "11.a2", "11.a11", "11.b2", "11.b11", "11.m2", "11.m11", "11", "11.a", "11b", "11c", "11m")]
    public void MavenOrder_MatchesMavensOwnExamples(params string[] increasing)
    {
        for (var i = 1; i < increasing.Length; i++)
        {
            Assert.True(MavenVersion.Compare(increasing[i - 1], increasing[i]) < 0, $"{increasing[i - 1]} < {increasing[i]}");
            Assert.True(MavenVersion.Compare(increasing[i], increasing[i - 1]) > 0, $"{increasing[i]} > {increasing[i - 1]}");
        }
    }

    [Theory]
    [InlineData("1", "1.0", "1.0.0", "1-0", "1.0-0", "1-ga", "1.0.0-final", "1-release")]
    [InlineData("1-cr1", "1-rc1", "1-rc-1")]
    [InlineData("1a1", "1-alpha-1", "1alpha1")]
    public void MavenEquality_MatchesMaven(params string[] equal)
    {
        foreach (var v in equal)
        {
            Assert.Equal(0, MavenVersion.Compare(equal[0], v));
        }
    }

    [Theory]
    [InlineData("1.0", "[1.0,2.0)", true)]
    [InlineData("2.0", "[1.0,2.0)", false)]
    [InlineData("2.0", "[1.0,2.0]", true)]
    [InlineData("0.9", "(,1.0]", true)]
    [InlineData("1.5", "[1.0]", false)]
    [InlineData("1.0", "[1.0]", true)]
    [InlineData("3.5", "[1.0,2.0),[3.0,)", true)]
    [InlineData("2.5", "[1.0,2.0),[3.0,)", false)]
    [InlineData("0.1", "1.0", true)] // a bare version is a recommendation, not a limit
    [InlineData("1.0-SNAPSHOT", "[1.0,)", false)]
    public void MavenRanges(string version, string range, bool expected) =>
        Assert.Equal(expected, MavenVersion.InRange(version, range));

    /// <summary>Semantic versioning's own precedence example (which Fabric follows), and Fabric's predicates.</summary>
    [Fact]
    public void FabricOrderAndPredicates()
    {
        string[] increasing = ["1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.2", "1.10"];
        for (var i = 1; i < increasing.Length; i++)
        {
            Assert.True(FabricVersion.Compare(increasing[i - 1], increasing[i]) < 0, $"{increasing[i - 1]} < {increasing[i]}");
        }

        Assert.Equal(0, FabricVersion.Compare("1.21", "1.21.0"));
        Assert.Equal(0, FabricVersion.Compare("0.6.0+mc1.21.1", "0.6.0+build.5")); // build data is ignored
        Assert.True(FabricVersion.Satisfies("1.21.1", "~1.21"));
        Assert.False(FabricVersion.Satisfies("1.22", "~1.21"));
        Assert.True(FabricVersion.Satisfies("1.9", "^1.2"));
        Assert.False(FabricVersion.Satisfies("2.0", "^1.2"));
        Assert.True(FabricVersion.Satisfies("1.21.10", "1.21.x"));
        Assert.False(FabricVersion.Satisfies("1.22.0", "1.21.x"));
        Assert.True(FabricVersion.Satisfies("1.21.1", ">=1.21 <1.22"));
        Assert.False(FabricVersion.Satisfies("1.21.2-beta.1", "<=1.21.1"));
        Assert.True(FabricVersion.Satisfies("1.20.1", "1.20.1 || 1.21.1"));
        Assert.True(FabricVersion.Satisfies("anything", "*"));
    }

    [Fact]
    public void JarVersion_ReadsTheRequestedModFromACandidatesFiles()
    {
        var files = new Dictionary<string, string>
        {
            ["META-INF/neoforge.mods.toml"] = "modLoader=\"javafml\"\n[[mods]]\nmodId=\"sodium\"\nversion=\"${file.jarVersion}\"\n[[mods]]\nmodId=\"sodium_extra\"\nversion=\"2.0\"\n",
            ["META-INF/MANIFEST.MF"] = "Manifest-Version: 1.0\nImplementation-Version: 0.6.13+mc1.21.1\n",
        };
        Assert.Equal("0.6.13+mc1.21.1", MinecraftGame.JarVersion(files, "sodium", "neoforge")); // from the manifest
        Assert.Equal("2.0", MinecraftGame.JarVersion(files, "sodium_extra", "neoforge"));
        Assert.Null(MinecraftGame.JarVersion(files, "other", "neoforge"));
    }

    /// <summary>Which profile mods need which, from the jars (a bundled mod counts as the mod that includes it).</summary>
    [Fact]
    public void Requirements_BetweenTheProfilesMods_AreReported()
    {
        var api = NeoMod("sodiumoptionsapi.jar", "sodiumoptionsapi", "Sodium Options API", "1.0", """
            [[dependencies.sodiumoptionsapi]]
                modId="reeses_sodium_options"
                type="required"
            [[dependencies.sodiumoptionsapi]]
                modId="iris"
                type="optional"
            """);
        var reeses = NeoMod("reeses.jar", "reeses_sodium_options", "Reese's Sodium Options", "1.8");
        var lights = NeoMod("lights.jar", "sodiumdynamiclights", "Sodium Dynamic Lights", "1.0", """
            [[dependencies.sodiumdynamiclights]]
                modId="veil"
                type="required"
            """);
        var sable = MinecraftGame.ReadJar("sable.jar", new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = "modLoader=\"javafml\"\n[[mods]]\nmodId=\"sable\"\nversion=\"2\"\n" },
            [], new Dictionary<string, IReadOnlyDictionary<string, string>> { ["META-INF/jarjar/veil.jar"] = new Dictionary<string, string> { ["META-INF/neoforge.mods.toml"] = "modLoader=\"javafml\"\n[[mods]]\nmodId=\"veil\"\nversion=\"4.3.3\"\n" } });
        var iris = NeoMod("iris.jar", "iris", "Iris", "1.8");
        var names = new Dictionary<string, string> { ["sodiumoptionsapi.jar"] = "sodium-options-api", ["reeses.jar"] = "reeses", ["lights.jar"] = "lights", ["sable.jar"] = "sable", ["iris.jar"] = "iris" };

        var requires = new List<ModRequiresDto>();
        MinecraftGame.Check([api, reeses, lights, sable, iris], "neoforge", "1.21.1", names, requires);
        Assert.Equal([("lights", "sable"), ("sodium-options-api", "reeses")], requires.Select(r => (r.Mod, r.Requires)).Order()); // optional ones don't count
    }

    [Theory]
    [InlineData("(,4.3.3)", "neoforge", "older than 4.3.3")]
    [InlineData("[0.6,0.7-alpha)", "neoforge", "0.6 or newer but older than 0.7-alpha")]
    [InlineData("[1.21.1]", "neoforge", "exactly 1.21.1")]
    [InlineData("[21.1,)", "neoforge", "21.1 or newer")]
    [InlineData("[0,)", "neoforge", "any version")]
    [InlineData(">=1.21 <1.22", "fabric", "1.21 or newer and older than 1.22")]
    [InlineData("~1.21", "fabric", "1.21.x")]
    [InlineData("1.20.1 || 1.21.1", "fabric", "exactly 1.20.1, or exactly 1.21.1")]
    [InlineData("*", "fabric", "any version")]
    public void VersionRules_InPlainWords(string range, string loader, string words) =>
        Assert.Equal(words, MinecraftGame.InWords(range, loader));

    [Fact]
    public void BundledJarNames_GiveTheirModIds()
    {
        Assert.Equal("fabric-api-base", MinecraftGame.BundledId("fabric-api-base-0.4.42+6573ed8c19.jar"));
        Assert.Equal("mixinextras", MinecraftGame.BundledId("mixinextras-neoforge-0.4.1.jar"));
        Assert.Equal("jei", MinecraftGame.BundledId("jei-1.21.1-neoforge-19.21.0.jar"));
    }

    [Fact]
    public void BrokenMetadata_IsIgnored_NotFatal()
    {
        var garbage = new[]
        {
            Jar("a.jar", "fabric.mod.json", "{ not json"),
            Jar("b.jar", "fabric.mod.json", "[1,2,3]"),
            Jar("c.jar", "META-INF/neoforge.mods.toml", "[[mods]]\nmodId=\nversion=\"'''\n[[dependencies.\n"),
            Jar("d.jar", "quilt.mod.json", "{\"quilt_loader\": {\"id\": 5}}"),
        };
        var problems = MinecraftGame.Check(garbage, "neoforge", "1.21.1");
        Assert.All(problems, p => Assert.NotEqual("missing-mod", p.Code));
    }

    /// <summary>
    /// Opt-in: MODIT_MC_JARS=&lt;mods folder&gt; (with MODIT_MC_LOADER, MODIT_MC_VERSION) checks real jars read-only and
    /// writes what it found to %TEMP%\modit-mc-check.txt.
    /// </summary>
    [Fact]
    public void RealModsFolder()
    {
        var folder = Environment.GetEnvironmentVariable("MODIT_MC_JARS");
        Assert.SkipUnless(folder is { Length: > 0 } && Directory.Exists(folder), "Set MODIT_MC_JARS to a mods folder to check real jars (read-only).");
        string[] entries = ["fabric.mod.json", "quilt.mod.json", "META-INF/neoforge.mods.toml", "META-INF/mods.toml", "META-INF/MANIFEST.MF"];
        var jars = new List<MinecraftGame.JarInfo>();
        foreach (var file in Directory.EnumerateFiles(folder!, "*.jar"))
        {
            using var zip = ZipFile.OpenRead(file);
            var found = new Dictionary<string, string>();
            foreach (var e in entries)
            {
                if (zip.GetEntry(e) is { Length: < 256 * 1024 } entry)
                {
                    using var reader = new StreamReader(entry.Open());
                    found[e] = reader.ReadToEnd();
                }
            }

            var bundled = zip.Entries.Select(x => x.FullName).Where(n => n.StartsWith("META-INF/jars/", StringComparison.Ordinal) || n.StartsWith("META-INF/jarjar/", StringComparison.Ordinal)).ToList();
            var nested = new Dictionary<string, IReadOnlyDictionary<string, string>>();
            foreach (var inner in zip.Entries.Where(x => bundled.Contains(x.FullName) && x.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
            {
                using var copy = new MemoryStream();
                using (var s = inner.Open())
                {
                    s.CopyTo(copy);
                }

                copy.Position = 0;
                using var innerZip = new ZipArchive(copy, ZipArchiveMode.Read);
                var innerFound = new Dictionary<string, string>();
                foreach (var e in entries)
                {
                    if (innerZip.GetEntry(e) is { Length: < 256 * 1024 } entry)
                    {
                        using var reader = new StreamReader(entry.Open());
                        innerFound[e] = reader.ReadToEnd();
                    }
                }

                nested[inner.FullName] = innerFound;
                bundled.AddRange(innerZip.Entries.Select(x => x.FullName).Where(n => n.StartsWith("META-INF/jars/", StringComparison.Ordinal) || n.StartsWith("META-INF/jarjar/", StringComparison.Ordinal))); // one level deeper, as the host lists
            }

            jars.Add(MinecraftGame.ReadJar(Path.GetFileName(file), found, bundled, nested));
        }

        var problems = MinecraftGame.Check(jars, Environment.GetEnvironmentVariable("MODIT_MC_LOADER") ?? "neoforge", Environment.GetEnvironmentVariable("MODIT_MC_VERSION") ?? "1.21.1");
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "modit-mc-check.txt"),
            new[] { $"{jars.Count} jars, {jars.Count(j => j.Mods.Count == 0)} without readable metadata" }.Concat(problems.Select(p => $"[{p.Severity}] {p.Code}: {p.Message}")));
    }
}

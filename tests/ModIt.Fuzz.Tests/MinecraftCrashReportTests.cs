using ModIt.Game.Minecraft;

namespace ModIt.Fuzz.Tests;

/// <summary>
/// The Minecraft plugin reads the newest crash report and names the mod that caused it (shapes copied from real
/// NeoForge, Forge and Fabric crash reports, with the long mixin lists cut).
/// </summary>
public sealed class MinecraftCrashReportTests
{
    private const string ReportFile = "crash-2026-11-30_03.17.03-client.txt";
    private static readonly DateTime Now = new(2026, 11, 30, 9, 0, 0);

    private const string ConfigCrash = """
        ---- Minecraft Crash Report ----

        // Hi. I'm Connector, and I'm a crashaholic
        =========================
        SINYTRA CONNECTOR IS PRESENT!
        =========================

        // What is this thing
        Please make sure this issue is not caused by Sable before reporting it to other mod authors.

        Time: 2026-11-30 03:17:03
        Description: Unexpected error

        java.lang.IllegalStateException: Cannot get config value before config is loaded.
        	at MC-BOOTSTRAP/com.google.common@32.1.2-jre/com.google.common.base.Preconditions.checkState(Preconditions.java:512) ~[guava-32.1.2-jre.jar%23130!/:?] {re:mixin}
        	at TRANSFORMER/neoforge@21.1.268/net.neoforged.neoforge.common.ModConfigSpec$ConfigValue.getRaw(ModConfigSpec.java:1235) ~[neoforge-21.1.268-universal.jar%23467!/:?] {re:mixin,re:classloading}
        	at TRANSFORMER/neoforge@21.1.268/net.neoforged.neoforge.common.ModConfigSpec$ConfigValue.get(ModConfigSpec.java:1222) ~[neoforge-21.1.268-universal.jar%23467!/:?] {re:mixin,re:classloading}
        	at TRANSFORMER/upcycle@2.0.0/xxrexraptorxx.upcycle.utils.Events.onClientTick(Events.java:48) ~[Upcycle-1.21-_v.2.0.0_.jar%23713!/:1.21-(v.2.0.0)] {re:classloading}
        	at MC-BOOTSTRAP/net.neoforged.bus/net.neoforged.bus.EventBus.post(EventBus.java:360) ~[bus-8.0.5.jar%23110!/:?] {}
        	at TRANSFORMER/neoforge@21.1.268/net.neoforged.neoforge.client.ClientHooks.fireClientTickPre(ClientHooks.java:1070) ~[neoforge-21.1.268-universal.jar%23467!/:?] {re:mixin,re:classloading,pl:mixin:A}
        	at TRANSFORMER/minecraft@1.21.1/net.minecraft.client.Minecraft.tick(Minecraft.java:1787) ~[client-1.21.1-20240808.144430-srg.jar%23466!/:?] {re:mixin,pl:mixin:APP:owo.mixins.json:MinecraftClientMixin from mod owo,pl:mixin:APP:sable.mixins.json:plot.MinecraftMixin from mod sable}
        	at java.base/java.lang.reflect.Method.invoke(Method.java:580) ~[?:?] {}
        	at cpw.mods.bootstraplauncher@2.0.2/cpw.mods.bootstraplauncher.BootstrapLauncher.main(BootstrapLauncher.java:69) [bootstraplauncher-2.0.2.jar:?] {}


        A detailed walkthrough of the error, its code path and all known details is as follows:
        ---------------------------------------------------------------------------------------

        -- Head --
        Thread: Render thread
        """;

    private static MinecraftGame.JarInfo NeoJar(string file, string id, string name, string version) =>
        MinecraftGame.ReadJar(file, new Dictionary<string, string>
        {
            ["META-INF/neoforge.mods.toml"] = $"""
                modLoader="javafml"
                loaderVersion="[4,)"
                license="MIT"
                [[mods]]
                modId="{id}"
                version="{version}"
                displayName="{name}"
                """,
        }, []);

    private static readonly MinecraftGame.JarInfo Upcycle = NeoJar("Upcycle-1.21-_v.2.0.0_.jar", "upcycle", "Upcycle", "2.0.0");
    private static readonly MinecraftGame.JarInfo Sable = NeoJar("sable-neoforge-1.21.1-2.0.6.jar", "sable", "Sable", "2.0.6");

    [Fact]
    public void ReadsTheModThatCrashed_NotTheGameOrLoaderOrLibraries()
    {
        var crash = MinecraftGame.ReadCrashReport(ConfigCrash, ReportFile);

        Assert.Equal("upcycle", crash.ModId);
        Assert.Equal("2.0.0", crash.ModVersion);
        Assert.Equal("Upcycle-1.21-_v.2.0.0_.jar", crash.JarFile);
        Assert.Equal("java.lang.IllegalStateException: Cannot get config value before config is loaded.", crash.Error);
        Assert.Equal(new DateTime(2026, 11, 30, 3, 17, 3), crash.Time);
    }

    [Fact]
    public void InstalledCulprit_IsAProblem_WithFixes()
    {
        var problem = MinecraftGame.CrashProblem([Sable, Upcycle], ReportFile, ConfigCrash, latestLogTail: null, Now,
            new Dictionary<string, string> { ["Upcycle-1.21-_v.2.0.0_.jar"] = "Upcycle" });

        Assert.NotNull(problem);
        Assert.Equal(("error", "crash"), (problem.Severity, problem.Code));
        Assert.Contains("because of Upcycle", problem.Message, StringComparison.Ordinal);
        Assert.EndsWith("because of Upcycle.", problem.Message, StringComparison.Ordinal); // one short sentence
        Assert.Contains("IllegalStateException: Cannot get config value", problem.Details, StringComparison.Ordinal); // the error, in the details
        Assert.DoesNotContain("java.lang.", problem.Details, StringComparison.Ordinal);
        Assert.Equal(["change-version", "remove"], problem.Actions.Select(a => a.Kind));
        Assert.All(problem.Actions, a => Assert.Equal(["Upcycle"], a.Mods));
        Assert.Equal("upcycle", problem.Actions[0].ModId);
    }

    [Fact]
    public void NothingIsShown_OnceTheCrashNoLongerApplies()
    {
        // Removed.
        Assert.Null(MinecraftGame.CrashProblem([Sable], ReportFile, ConfigCrash, null, Now));

        // Changed to another version (another file).
        Assert.Null(MinecraftGame.CrashProblem([NeoJar("Upcycle-1.21-_v.2.1.0_.jar", "upcycle", "Upcycle", "2.1.0")], ReportFile, ConfigCrash, null, Now));

        // Too long ago.
        Assert.Null(MinecraftGame.CrashProblem([Upcycle], ReportFile, ConfigCrash, null, Now.AddDays(8)));

        // The game ran again since: latest.log is from a later start.
        Assert.Null(MinecraftGame.CrashProblem([Upcycle], ReportFile, ConfigCrash, "[09:01:02] [Render thread/INFO]: Stopping!", Now));
    }

    [Fact]
    public void StillShown_WhenTheLogEndsWithThisCrash_OrTheSameBuildWasRenamed()
    {
        var tail = $"""
            [03:17:03] [Render thread/FATAL] [net.minecraft.client.Minecraft/]: Unreported exception thrown!
            #@!@# Game crashed! Crash report saved to: #@!@# C:\Games\Pack\crash-reports\{ReportFile}
            """;
        Assert.NotNull(MinecraftGame.CrashProblem([Upcycle], ReportFile, ConfigCrash, tail, Now));

        // Same mod and version under another file name (e.g. downloaded again from another site).
        Assert.NotNull(MinecraftGame.CrashProblem([NeoJar("upcycle-neoforge-2.0.0.jar", "upcycle", "Upcycle", "1.21-2.0.0")], ReportFile, ConfigCrash, null, Now));
    }

    [Fact]
    public void TheDeepestCause_IsLookedAtFirst()
    {
        const string report = """
            Description: Ticking entity

            java.lang.RuntimeException: Ticking entity
            	at TRANSFORMER/create@6.0.10/com.simibubi.create.Foo.tick(Foo.java:10) ~[create-1.21.1-6.0.10.jar%23200!/:?] {}
            	at TRANSFORMER/minecraft@1.21.1/net.minecraft.server.Level.tick(Level.java:1) ~[server.jar:?] {}
            Caused by: java.lang.NullPointerException: Cannot invoke "Object.hashCode()" because "key" is null
            	at java.base/java.util.HashMap.get(HashMap.java:1) ~[?:?] {}
            	at TRANSFORMER/aeronautics@1.3.3/dev.eriksonn.aeronautics.Bar.find(Bar.java:5) ~[aeronautics.jar%23201!/:?] {}
            	... 12 more

            A detailed walkthrough of the error
            """;

        var crash = MinecraftGame.ReadCrashReport(report);
        Assert.Equal("aeronautics", crash.ModId);
        Assert.StartsWith("java.lang.NullPointerException", crash.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ModCodeInjectedIntoTheGame_MixinErrors_AndSuspectedMods_AreRead()
    {
        var handler = MinecraftGame.ReadCrashReport("""
            Description: Rendering screen

            java.lang.ArrayIndexOutOfBoundsException: Index 3 out of bounds for length 3
            	at TRANSFORMER/minecraft@1.21.1/net.minecraft.client.gui.Gui.handler$zcd000$immediatelyfast$renderHotbar(Gui.java:1) ~[client.jar:?] {}
            	at TRANSFORMER/minecraft@1.21.1/net.minecraft.client.gui.Gui.render(Gui.java:2) ~[client.jar:?] {}
            """);
        Assert.Equal("immediatelyfast", handler.ModId);

        var mixin = MinecraftGame.ReadCrashReport("""
            Description: Initializing game

            org.spongepowered.asm.mixin.injection.throwables.InjectionError: Critical injection failure: @Inject annotation on onTick could not find any targets matching 'tick' in net.minecraft.client.Minecraft. Using refmap foo.refmap.json [PREINJECT Applicator Phase -> foo.mixins.json:MinecraftMixin from mod foo -> Prepare Injections -> handler$aaa000$foo$onTick]
            	at org.spongepowered.asm.mixin.injection.struct.InjectionInfo.validateTargets(InjectionInfo.java:1)
            	at org.spongepowered.asm.mixin.transformer.MixinApplicatorStandard.apply(MixinApplicatorStandard.java:2)
            """);
        Assert.Equal("foo", mixin.ModId);

        var suspected = MinecraftGame.ReadCrashReport("""
            Description: Exception in server tick loop

            java.lang.StackOverflowError: null

            -- System Details --
            Suspected Mods: Upcycle (upcycle), Version: 2.0.0
            """);
        Assert.Equal("upcycle", suspected.ModId);
    }

    [Fact]
    public void ACrashInTheGameItself_NamesNoMod_AndShowsNothing()
    {
        const string report = """
            Description: Unexpected error

            java.lang.OutOfMemoryError: Java heap space
            	at TRANSFORMER/minecraft@1.21.1/net.minecraft.client.Minecraft.tick(Minecraft.java:1787) ~[client.jar:?] {re:mixin,pl:mixin:APP:sodium-common.mixins.json:core.MinecraftMixin from mod sodium}
            	at java.base/java.lang.Thread.run(Thread.java:1583) ~[?:?] {}
            """;

        Assert.Null(MinecraftGame.ReadCrashReport(report).ModId);
        Assert.Null(MinecraftGame.CrashProblem([Upcycle], ReportFile, report, null, Now));
    }

    [Theory]
    [InlineData("crash-2026-11-30_03.17.03-client.txt", true)]
    [InlineData("crash-2026-01-02_23.59.59-server.txt", true)]
    [InlineData("crash-2026-01-02-client.txt", false)]
    [InlineData("latest.log", false)]
    public void CrashFileNames_GiveTheirTime(string name, bool hasTime) =>
        Assert.Equal(hasTime, MinecraftGame.CrashTime(name) is not null);

    [Fact]
    public void GarbageNeverThrows()
    {
        const string alphabet = "at ()[]@/$:\n Description:Caused by: x~%!.";
        var random = new Random(7);
        foreach (var length in new[] { 0, 1, 50, 2000 })
        {
            var text = new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            _ = MinecraftGame.ReadCrashReport(text, "crash-9999-99-99_99.99.99-client.txt");
            _ = MinecraftGame.CrashProblem([Upcycle], "crash-x.txt", text, text, Now);
        }
    }
}

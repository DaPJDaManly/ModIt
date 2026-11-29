using System.IO.Compression;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Installation.Tests;

/// <summary>Diagnostics bundles and crash logs: useful content, and no personal data.</summary>
public sealed class DiagnosticsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "diag-" + Guid.NewGuid().ToString("N")[..10]);

    [Fact]
    public void Redactor_RemovesProfilePaths_UserName_Emails_AndSecrets()
    {
        var r = new Redactor(@"C:\Users\alexandra", "alexandra");
        var text = r.Apply("""
            Game at C:\Users\alexandra\Games\Skyrim and c:/users/alexandra/x
            signed in as alexandra (alex.doe+mods@example.co.uk)
            Authorization: Bearer abcdef0123456789
            {"apikey": "SECRET123456", "token":"tok_998877"} password=hunter22 x-api-key: 11112222
            """);
        Assert.DoesNotContain("alexandra", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.co.uk", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdef0123456789", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET123456", text, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_998877", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter22", text, StringComparison.Ordinal);
        Assert.DoesNotContain("11112222", text, StringComparison.Ordinal);
        Assert.Contains(@"%USERPROFILE%\Games\Skyrim", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Bundle_DescribesGamesProfilesAndOperations_WithoutPersonalData()
    {
        var fakeProfile = Path.Combine(_root, "Users", "jordan-smith");
        var gameDir = Path.Combine(fakeProfile, "Games", "TestGame");
        Directory.CreateDirectory(gameDir);
        var app = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs());
        app.RegisterGame("tg", "Test Game", "test", new GameDefinition { Roots = new() { ["game"] = "" }, DefaultInstallPlan = InstallPlan.Everything("game") });
        app.AddInstallation("tg", gameDir);
        app.CreateProfile("tg", "Main");
        var zip = Path.Combine(_root, "a.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var s = z.CreateEntry("mod.txt").Open();
            s.Write("hello"u8);
        }

        app.InstallMod("tg", zip, "Mod");
        app.AddModToProfile("tg", "Main", "Mod");
        app.Deploy("tg", "Main");
        CrashLog.Write(CrashLog.Directory(app), new InvalidOperationException($"boom in {gameDir}"), "test");

        var bundle = Path.Combine(_root, "diag.zip");
        var sections = DiagnosticsBundle.Write(app, bundle, [("plugins.txt", "token=abc12345 contact jordan@example.com")], new Redactor(fakeProfile, "jordan-smith"));
        Assert.Contains("system.txt", sections);
        Assert.Contains(sections, s => s.StartsWith("crashes/crash-", StringComparison.Ordinal));

        using var read = ZipFile.OpenRead(bundle);
        string Text(string name)
        {
            using var reader = new StreamReader(read.GetEntry(name)!.Open());
            return reader.ReadToEnd();
        }

        var all = string.Join("\n", read.Entries.Select(e => Text(e.FullName)));
        Assert.Contains("profile 'Main': 1 mod(s), 1 enabled", Text("games.txt"), StringComparison.Ordinal);
        Assert.Contains("deploy", Text("operations.txt"), StringComparison.Ordinal);
        Assert.Contains(ModItApp.AppVersion, Text("system.txt"), StringComparison.Ordinal);
        Assert.DoesNotContain("jordan", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abc12345", all, StringComparison.Ordinal);
        Assert.Contains("boom in %USERPROFILE%", all, StringComparison.Ordinal);
    }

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
}

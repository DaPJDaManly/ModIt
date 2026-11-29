using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Installation.Tests;

/// <summary>A throwaway ModIt data directory plus a fake game folder.</summary>
public sealed class TestEnv : IDisposable
{
    public const string GameId = "testgame";

    public TestEnv(string? name = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "modit-tests", (name ?? "env") + "-" + Guid.NewGuid().ToString("N")[..12]);
        Home = Path.Combine(Root, "home");
        GameDir = Path.Combine(Root, "game");
        ArchivesDir = Path.Combine(Root, "archives");
        Directory.CreateDirectory(GameDir);
        Directory.CreateDirectory(ArchivesDir);
        App = Open();
    }

    public string Root { get; }

    public string Home { get; }

    public string GameDir { get; }

    public string ArchivesDir { get; }

    public ModItApp App { get; private set; }

    public ModItApp Open(ICrashInjector? crash = null) => ModItApp.Open(Home, PlatformFactory.CreateForCurrentOs(), crash);

    /// <summary>Simulates an application restart (fresh services over the same data directory).</summary>
    public ModItApp Restart(ICrashInjector? crash = null)
    {
        SqliteDatabase.ClearAllPools();
        App = Open(crash);
        return App;
    }

    public void RegisterGame()
    {
        App.RegisterGame(GameId, "Test Game", "dev.testgame", new GameDefinition
        {
            Roots = new() { ["game"] = "" },
            // No top-folder stripping in tests, so archive paths map 1:1 to game paths.
            DefaultInstallPlan = InstallPlan.Everything("game") with { StripSingleTopFolder = false },
        });
        App.AddInstallation(GameId, GameDir);
    }

    public void WriteGameFile(string rel, string content)
    {
        var path = Path.Combine(GameDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public string ReadGameFile(string rel) => File.ReadAllText(Path.Combine(GameDir, rel));

    public string MakeZip(string name, IReadOnlyDictionary<string, string> files)
    {
        var path = Path.Combine(ArchivesDir, name + "-" + Guid.NewGuid().ToString("N")[..6] + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (rel, content) in files)
        {
            using var s = zip.CreateEntry(rel).Open();
            s.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    public InstallResult InstallMod(string name, IReadOnlyDictionary<string, string> files, string version = "1") =>
        App.InstallMod(GameId, MakeZip(name, files), name, version);

    /// <summary>Content snapshot of the game folder: every file's SHA-256 and every directory.</summary>
    public Snapshot SnapshotGame() => Snapshot.Of(GameDir);

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            if (Directory.Exists(Root))
            {
                foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                }

                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort; temp folder cleanup must not fail tests.
        }
    }
}

public sealed record Snapshot(SortedDictionary<string, string> Files, SortedSet<string> Dirs)
{
    public static Snapshot Of(string root)
    {
        var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            dirs.Add(Path.GetRelativePath(root, d).Replace('\\', '/'));
        }

        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            files[Path.GetRelativePath(root, f).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
        }

        return new Snapshot(files, dirs);
    }

    public void AssertEqual(Snapshot expected, string because)
    {
        var missing = expected.Files.Keys.Except(Files.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var extra = Files.Keys.Except(expected.Files.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var changed = expected.Files.Keys.Intersect(Files.Keys, StringComparer.OrdinalIgnoreCase).Where(k => expected.Files[k] != Files[k]).ToList();
        var missingDirs = expected.Dirs.Except(Dirs, StringComparer.OrdinalIgnoreCase).ToList();
        var extraDirs = Dirs.Except(expected.Dirs, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count + extra.Count + changed.Count + missingDirs.Count + extraDirs.Count > 0)
        {
            Assert.Fail($"{because}: missing [{string.Join(", ", missing)}] extra [{string.Join(", ", extra)}] changed [{string.Join(", ", changed)}] " +
                        $"missingDirs [{string.Join(", ", missingDirs)}] extraDirs [{string.Join(", ", extraDirs)}]");
        }
    }
}

public static class Files
{
    public static Dictionary<string, string> Of(params (string Path, string Content)[] items) => items.ToDictionary(i => i.Path, i => i.Content);
}

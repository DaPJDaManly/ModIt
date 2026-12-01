namespace ModIt.Platform;

/// <summary>Finds games installed through store clients. Plugins never scan disks themselves (GAME_INTEGRATION_SPEC.md §2.1).</summary>
public interface IGameStoreLocator
{
    /// <summary>Install folder of a Steam app, or null if not installed.</summary>
    string? FindSteamApp(string appId);

    /// <summary>
    /// Artwork the store client already keeps on this PC (never downloaded by ModIt): "header" (wide card), "hero"
    /// (banner), "logo" (transparent title) or "capsule" (portrait). Null when there is none.
    /// </summary>
    string? FindArtwork(string appId, string kind) => null;
}

public sealed class NoGameStores : IGameStoreLocator
{
    public static NoGameStores Instance { get; } = new();

    public string? FindSteamApp(string appId) => null;
}

/// <summary>Opens URIs with the system handler (e.g. steam://rungameid/…). Only allow-listed schemes.</summary>
public interface IUriLauncher
{
    void Open(Uri uri);

    /// <summary>Starts a program the core chose: one ModIt set up in its own folder for a game, or a launcher the game's plugin names in the game's folder.</summary>
    void Start(string program, IReadOnlyList<string> args, string? workingDirectory) =>
        throw new PlatformNotSupportedException("Starting programs isn't available on this platform.");

    /// <summary>
    /// Runs a setup program ModIt downloaded (the person agreed) and waits for it to finish; returns its exit code.
    /// <paramref name="commandLine"/> is passed as written. Windows may ask the person to allow it.
    /// </summary>
    int RunAndWait(string program, string commandLine, CancellationToken cancellationToken) =>
        throw new PlatformNotSupportedException("Running setup programs isn't available on this platform.");

    /// <summary>The current user's running programs whose executable lies inside <paramref name="folder"/>.</summary>
    IReadOnlyList<RunningProgram> ProgramsUnder(string folder) => [];

    /// <summary>Ends a program found by <see cref="ProgramsUnder"/>, if it's still the same executable.</summary>
    void End(RunningProgram program)
    {
    }
}

/// <summary>A running program: its process id, executable, whether it shows a window, and the CPU time it has used.</summary>
public sealed record RunningProgram(int Id, string Path, bool HasWindow, TimeSpan CpuTime);

public static class SteamLibraryParser
{
    /// <summary>Extracts library folder paths from Steam's libraryfolders.vdf.</summary>
    public static IReadOnlyList<string> ParseLibraryFolders(string vdf)
    {
        var result = new List<string>();
        foreach (var raw in vdf.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = QuotedValue(line, 1);
            if (value is not null)
            {
                result.Add(value.Replace(@"\\", @"\", StringComparison.Ordinal));
            }
        }

        return result;
    }

    /// <summary>Reads "installdir" from an appmanifest_*.acf file.</summary>
    public static string? ParseInstallDir(string acf)
    {
        foreach (var raw in acf.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("\"installdir\"", StringComparison.OrdinalIgnoreCase))
            {
                return QuotedValue(line, 1);
            }
        }

        return null;
    }

    private static string? QuotedValue(string line, int index)
    {
        var parts = line.Split('"');
        // "key" "value" → ["", key, "\t\t", value, ""]
        var values = parts.Where((_, i) => i % 2 == 1).ToList();
        return values.Count > index ? values[index] : null;
    }
}

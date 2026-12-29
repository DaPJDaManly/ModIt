using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Installation;

namespace ModIt.Core;

/// <summary>A tool ModIt has downloaded: its version and where its program is.</summary>
public sealed record InstalledTool(string Version, string ExePath)
{
    /// <summary>The person agreed to start it (asked once: it runs as a normal program, outside the plugin sandbox).</summary>
    public bool Trusted { get; init; }

    /// <summary>The user chose this program themselves; ModIt doesn't offer updates for it.</summary>
    public bool FromFile { get; init; }
}

/// <summary>How to start a tool: the program, its arguments (with the game's folders filled in) and its folder.</summary>
public sealed record ToolCommand(string ExePath, IReadOnlyList<string> Arguments, string WorkingDirectory);

/// <summary>
/// Programs people use with a game (GameTypeDescriptor.Tools). A source offering content type "tool" finds the newest
/// release file matching the tool's pattern; ModIt downloads it (checked like any download), unpacks it with the usual
/// archive checks into its own tools folder (one folder per tool, the previous version replaced), and remembers where
/// the program is. Starting it is up to the app (and the person, who is asked once).
/// </summary>
public sealed partial class ToolService(ModItApp app)
{
    public const string Content = "tool";
    private const string StateFile = "modit-tool.json";
    private const string TrustFile = "modit-trusted";

    private static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    private string FolderOf(GameTypeDescriptor type, GameTool tool) => Path.Combine(app.Paths.Home, "tools", $"{type.PluginId}.{tool.Id}");

    /// <summary>The source that downloads tools for this game type, if one is turned on.</summary>
    public ModSourceInfo? SourceFor(GameTypeDescriptor type) => app.Sources.SourcesFor(type.Key).FirstOrDefault(s => s.ContentTypes.Contains(Content));

    public InstalledTool? Installed(GameTypeDescriptor type, GameTool tool)
    {
        var state = Path.Combine(FolderOf(type, tool), StateFile);
        try
        {
            if (File.Exists(state) && JsonSerializer.Deserialize<InstalledTool>(File.ReadAllText(state)) is { } t &&
                (t.FromFile || File.Exists(t.ExePath))) // a file the user chose can be away for now (e.g. in a modlist that isn't deployed)
            {
                return t.Trusted || !IsTrusted(type, tool) ? t : t with { Trusted = true };
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private Dictionary<string, string> Context(GameTool tool) => new(StringComparer.Ordinal) { ["contentType"] = Content, ["asset"] = tool.Asset! };

    /// <summary>The newest version the source has (to offer an update), or null when it can't tell.</summary>
    public string? Latest(GameTypeDescriptor type, GameTool tool, CancellationToken cancellationToken = default)
    {
        if (!tool.CanDownload || SourceFor(type) is not { } source)
        {
            return null;
        }

        return app.Sources.Resolve(source.PluginId, type.Key, tool.Package!, null, cancellationToken, Context(tool)).Version;
    }

    /// <summary>Downloads the newest version of the tool and unpacks it, replacing the one kept before.</summary>
    public InstalledTool Install(GameTypeDescriptor type, GameTool tool, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!tool.CanDownload)
        {
            throw new ModItException($"{tool.Name} can't be downloaded automatically; get it from its page.");
        }

        var source = SourceFor(type) ?? throw new ModItException("No plugin that downloads tools is turned on. Turn on Tool downloads in Plugins.");
        var context = Context(tool);
        var release = app.Sources.Resolve(source.PluginId, type.Key, tool.Package!, null, cancellationToken, context);
        var folder = FolderOf(type, tool);
        var temp = Path.Combine(app.Paths.TempDir, "tool-" + Storage.Ids.New());
        var target = Path.Combine(folder, Safe(release.Version) + "-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(temp);
            if (tool.IsInstaller && !IsTrusted(type, tool))
            {
                throw new ModItException($"{tool.Name} comes as a setup program; agree to run it first.");
            }

            var file = app.Sources.Download(source.PluginId, type.Key, release, temp, progress, cancellationToken, context);
            if (tool.IsInstaller)
            {
                RunInstaller(tool, file, target, cancellationToken);
            }
            else if (ArchiveExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                Archives.SafeArchiveExtractor.Extract(file, target, new Archives.ExtractionLimits { MaxTotalBytes = 4L * 1024 * 1024 * 1024, MaxEntries = 100_000 }, cancellationToken);
            }
            else
            {
                Directory.CreateDirectory(target);
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }

            // The program: the file with the tool's name nearest the top.
            var exe = Directory.EnumerateFiles(target, tool.Exe!, SearchOption.AllDirectories)
                .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).FirstOrDefault()
                ?? throw new ModItException($"{tool.Name} {release.Version} was downloaded, but {tool.Exe} isn't in it. The project may have changed how it's packaged.");
            var installed = new InstalledTool(release.Version, exe) { Trusted = IsTrusted(type, tool) || (Installed(type, tool)?.Trusted ?? false) };
            File.WriteAllText(Path.Combine(folder, StateFile), JsonSerializer.Serialize(installed));

            // The version kept before goes (its folder, not this one).
            foreach (var old in Directory.EnumerateDirectories(folder).Where(d => !Path.GetFullPath(d).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)))
            {
                ContentStore.DeleteDirectoryPublic(old);
            }

            return installed;
        }
        catch
        {
            ContentStore.DeleteDirectoryPublic(target);
            throw;
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(temp);
        }
    }

    /// <summary>
    /// Runs a tool's setup program into <paramref name="target"/> and waits for it. The arguments are the plugin's (checked
    /// when it was loaded) with ${folder} filled in; each is quoted when it has spaces, except the last, which setup
    /// programs read as written.
    /// </summary>
    private void RunInstaller(GameTool tool, string installer, string target, CancellationToken cancellationToken)
    {
        if (!Path.GetExtension(installer).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ModItException($"{tool.Name}'s release file isn't a setup program. The project may have changed how it's packaged.");
        }

        var launcher = app.ProgramLauncher ?? throw new ModItException("Running setup programs isn't available on this platform.");
        var args = tool.InstallerArguments.Select(a => a.Replace("${folder}", target, StringComparison.Ordinal)).ToList();
        var commandLine = string.Join(' ', args.Select((a, i) => i < args.Count - 1 && a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));
        Directory.CreateDirectory(target);
        int exitCode;
        try
        {
            exitCode = launcher.RunAndWait(installer, commandLine, cancellationToken);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new ModItException($"{tool.Name}'s setup was cancelled, so it wasn't installed.");
        }

        if (exitCode != 0)
        {
            throw new ModItException($"{tool.Name}'s setup ended with an error (code {exitCode}), so it wasn't installed.");
        }
    }

    /// <summary>Whether the person agreed to run the tool (its setup program, or the tool itself).</summary>
    public bool IsTrusted(GameTypeDescriptor type, GameTool tool) => File.Exists(Path.Combine(FolderOf(type, tool), TrustFile));

    /// <summary>Remembers that the person agreed to run the tool; asked before its first start, or before running its setup.</summary>
    public void Trust(GameTypeDescriptor type, GameTool tool)
    {
        var folder = FolderOf(type, tool);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, TrustFile), "yes");
        if (Installed(type, tool) is { } t)
        {
            File.WriteAllText(Path.Combine(folder, StateFile), JsonSerializer.Serialize(t with { Trusted = true }));
        }
    }

    /// <summary>
    /// The enabled mod in a modlist that brings the tool (its program at <see cref="GameTool.ModExe"/>), for tools people
    /// install like mods; null when none does.
    /// </summary>
    public (string Mod, string Version)? InModlist(string gameId, string modlist, GameTool tool) =>
        tool.ModExe is { } exe && app.Library.ListProfileMods(app.ResolveProfile(gameId, modlist).Id)
            .LastOrDefault(r => r.Enabled && app.Library.HasStagingFile(r.StagingId, exe.Root, exe.Path)) is { } row
            ? (row.ModName, row.Version)
            : null;

    private const string ModTrustFile = "modit-trusted-mod";

    /// <summary>The person agreed to run the copy that came as a mod (asked apart from the one ModIt downloads as a tool).</summary>
    public bool IsModCopyTrusted(GameTypeDescriptor type, GameTool tool) => File.Exists(Path.Combine(FolderOf(type, tool), ModTrustFile));

    public void TrustModCopy(GameTypeDescriptor type, GameTool tool)
    {
        Directory.CreateDirectory(FolderOf(type, tool));
        File.WriteAllText(Path.Combine(FolderOf(type, tool), ModTrustFile), "yes");
    }

    /// <summary>Removes the tool's folder in ModIt (a program picked where it was stays there), and a tool of the user's own from the list.</summary>
    public void Remove(GameTypeDescriptor type, GameTool tool)
    {
        ContentStore.DeleteDirectoryPublic(FolderOf(type, tool));
        if (IsOwn(tool))
        {
            WriteOwn(type, ReadOwn(type).Where(t => t.Id != tool.Id).ToList());
        }
    }

    /// <summary>
    /// Whether the game folder holds exactly this modlist: it's the one deployed, with no change waiting. Tools look at
    /// the game folder, so they see only that modlist's mods (plus the game's own files) only then.
    /// </summary>
    public (string? Deployed, int Pending) GameFolderState(string gameId, string modlist)
    {
        var inst = app.ResolveInstallation(gameId);
        var deployed = app.Library.FindDeployment(inst.Id)?.ProfileId is long id ? app.Library.GetProfile(id).Name : null;
        return (deployed, app.PreviewDeploy(gameId, modlist).Plan.Ops.Count);
    }

    /// <summary>How to start the tool for a game: its arguments with the game's folders filled in.</summary>
    public ToolCommand CommandFor(string gameId, GameTool tool)
    {
        var game = app.ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = app.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType)
                   ?? throw new ModItException("This game's plugin isn't turned on.");
        var roots = ModItApp.RootsOf(app.ResolveInstallation(gameId));
        // The copy ModIt downloaded, else the one a mod put in the modlist's game folder (deployed by now).
        var own = Installed(type, tool);
        var program = own is { FromFile: true } ? InDeployedFolder(gameId, own.ExePath, roots.GetValueOrDefault("game")) : own?.ExePath;
        if (program is null && tool.ModExe is { } mod && roots.TryGetValue(mod.Root, out var modRoot) &&
            Path.Combine(modRoot, mod.Path.Replace('/', Path.DirectorySeparatorChar)) is var inGame && File.Exists(inGame))
        {
            program = Path.GetFullPath(inGame);
        }

        if (program is null)
        {
            throw new ModItException($"{tool.Name} isn't downloaded yet.");
        }

        if (!File.Exists(program))
        {
            throw new ModItException($"{tool.Name}'s program isn't at {program} any more. Add it from its file again.");
        }

        var args = tool.Arguments.Select(a => Regex.Replace(a, @"\$\{root:([^}]+)\}", m => roots.TryGetValue(m.Groups[1].Value, out var path) ? path.TrimEnd('\\') : m.Value)).ToList();
        return new ToolCommand(program, args, Path.GetDirectoryName(program)!);
    }

    private static string Safe(string version)
    {
        var s = string.Concat(version.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'));
        return s.Length == 0 ? "tool" : s.Length > 40 ? s[..40] : s;
    }
}

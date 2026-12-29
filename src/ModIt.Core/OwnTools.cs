using System.Text.Json;
using ModIt.Installation;

namespace ModIt.Core;

/// <summary>A tool archive the user picked, unpacked into Folder, with the programs in it (paths inside it, nearest the top first).</summary>
public sealed record UnpackedTool(string Folder, IReadOnlyList<string> Programs);

/// <summary>
/// Tools the user adds from a file: a program they already have, or one in an archive (unpacked into ModIt's tools
/// folder). It takes the place of one of the game's tools, or is a tool of the user's own. A program picked where it is
/// stays there: ModIt only remembers it, and never changes or deletes it.
/// </summary>
public sealed partial class ToolService
{
    private const string OwnPrefix = "own-";
    private const int MaxPrograms = 40;

    private sealed record OwnTool(string Id, string Name);

    private string OwnToolsFile(GameTypeDescriptor type) => Path.Combine(app.Paths.Home, "tools", $"{type.PluginId}.own-tools.json");

    private List<OwnTool> ReadOwn(GameTypeDescriptor type)
    {
        try
        {
            return File.Exists(OwnToolsFile(type)) ? JsonSerializer.Deserialize<List<OwnTool>>(File.ReadAllText(OwnToolsFile(type))) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteOwn(GameTypeDescriptor type, List<OwnTool> tools)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OwnToolsFile(type))!);
        File.WriteAllText(OwnToolsFile(type), JsonSerializer.Serialize(tools));
    }

    public static bool IsOwn(GameTool tool) => tool.Id.StartsWith(OwnPrefix, StringComparison.Ordinal);

    /// <summary>The game's tools, then the user's own.</summary>
    public IReadOnlyList<GameTool> All(GameTypeDescriptor type) =>
        [.. type.Tools, .. ReadOwn(type).Select(t => new GameTool(t.Id, t.Name, "Added by you from a file."))];

    /// <summary>A new tool of the user's own (or the one with that name, whose program is then replaced).</summary>
    public GameTool AddOwn(GameTypeDescriptor type, string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80)
        {
            throw new ModItException("Give the tool a name of up to 80 characters.");
        }

        var tools = ReadOwn(type);
        var tool = tools.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (tool is null)
        {
            tools.Add(tool = new OwnTool(OwnPrefix + Guid.NewGuid().ToString("N")[..12], name));
            WriteOwn(type, tools);
        }

        return All(type).First(t => t.Id == tool.Id);
    }

    public static bool IsArchive(string file) => ArchiveExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>Unpacks an archive with a tool in it, to choose its program from. Discard it when it isn't used.</summary>
    public UnpackedTool Unpack(string archive, CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine(app.Paths.Home, "tools", "unpacked-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            Archives.SafeArchiveExtractor.Extract(archive, folder, new Archives.ExtractionLimits { MaxTotalBytes = 4L * 1024 * 1024 * 1024, MaxEntries = 100_000 }, cancellationToken);
            var programs = Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f))
                .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxPrograms).ToList();
            return programs.Count > 0 ? new UnpackedTool(folder, programs) : throw new ModItException($"There's no program (.exe) in {Path.GetFileName(archive)}.");
        }
        catch
        {
            ContentStore.DeleteDirectoryPublic(folder);
            throw;
        }
    }

    public static void Discard(UnpackedTool unpacked) => ContentStore.DeleteDirectoryPublic(unpacked.Folder);

    /// <summary>
    /// Makes a program the one ModIt runs for a tool, in place of the copy it had. With <paramref name="unpacked"/>, the
    /// program is in that folder, which becomes the tool's. The user is asked again before its first start.
    /// </summary>
    public InstalledTool AddFromFile(GameTypeDescriptor type, GameTool tool, string program, UnpackedTool? unpacked = null)
    {
        program = Path.GetFullPath(program);
        if (!Path.GetExtension(program).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !IsProgram(program))
        {
            throw new ModItException($"{Path.GetFileName(program)} isn't a Windows program (.exe).");
        }

        var folder = FolderOf(type, tool);
        if (program.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ModItException("That file is in the copy ModIt already has of this tool. Choose the original file or its archive.");
        }

        ContentStore.DeleteDirectoryPublic(folder); // ModIt's own copy and the consent given for it
        Directory.CreateDirectory(folder);
        if (unpacked is not null)
        {
            var inside = Path.GetRelativePath(unpacked.Folder, program);
            var target = Path.Combine(folder, "files");
            Directory.Move(unpacked.Folder, target);
            program = Path.Combine(target, inside);
        }

        var installed = new InstalledTool(app.ReadFileVersion(program) ?? "", program) { FromFile = true };
        File.WriteAllText(Path.Combine(folder, StateFile), JsonSerializer.Serialize(installed));
        return installed;
    }

    /// <summary>It starts the way every Windows program does, so a renamed document or script isn't taken for one.</summary>
    private static bool IsProgram(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModItException($"Couldn't read {Path.GetFileName(file)}: {ex.Message}");
        }
    }

    /// <summary>
    /// A program picked inside a modlist's own game folder works on the folder it's in, so for another modlist the same
    /// file in that one's folder is run.
    /// </summary>
    private string InDeployedFolder(string gameId, string program, string? gameRoot)
    {
        foreach (var profile in app.Library.ListProfiles(app.ResolveInstallation(gameId).Id))
        {
            var root = Path.Combine(app.ModlistDirectoryOf(gameId, profile.Name), "root") + Path.DirectorySeparatorChar;
            if (gameRoot is not null && program.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                var here = Path.GetFullPath(Path.Combine(gameRoot, program[root.Length..]));
                return File.Exists(here) ? here : throw new ModItException($"{Path.GetFileName(program)} is a file of the modlist \"{profile.Name}\", and this modlist doesn't have it.");
            }
        }

        return program;
    }
}

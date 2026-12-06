using System.Text.Json;
using ModIt.Installation;
using ModIt.Installation.Fomod;
using ModIt.Storage;

namespace ModIt.Core;

public sealed partial class ModItApp
{
    /// <summary>Asks a FOMOD installer's options when a mod has one (the desktop's wizard); null where nobody can be asked.</summary>
    public IFomodPrompt? FomodPrompt { get; set; }

    /// <summary>
    /// Runs a mod's FOMOD installer: reads fomod/ModuleConfig.xml (never a script), asks the user its options, and returns a
    /// plan that installs exactly the chosen files into the installer's root.
    /// </summary>
    private (InstallPlan Plan, IReadOnlyList<string> Notes) FomodPlan(GameRow game, string root, IReadOnlyList<string> files, FomodInstall fomod,
        CancellationToken cancellationToken)
    {
        var configPath = files.FirstOrDefault(f => f.Replace('\\', '/').Equals(fomod.Folder + "fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase))
                         ?? throw new ModItException("This mod's installer file (fomod/ModuleConfig.xml) is missing.");
        var config = FomodReader.Read(File.ReadAllBytes(Path.Combine(root, configPath)));
        var inner = files.Select(f => f.Replace('\\', '/'))
            .Where(f => f.StartsWith(fomod.Folder, StringComparison.OrdinalIgnoreCase))
            .Select(f => f[fomod.Folder.Length..])
            .ToList();

        var session = new FomodSession(config, FileStateIn(game, fomod.Root));
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string? ImagePath(string path)
        {
            if (FomodSession.Clean(path) is not { } clean || inner.FirstOrDefault(f => f.Equals(clean, StringComparison.OrdinalIgnoreCase)) is not { } actual)
            {
                return null;
            }

            var full = Path.GetFullPath(Path.Combine(root, fomod.Folder + actual));
            return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) && IsPicture(full) ? full : null;
        }

        if (config.Steps.Count > 0)
        {
            var prompt = FomodPrompt
                         ?? throw new ModItException($"{config.ModuleName} has an installer with options to choose. Install it from ModIt's window to choose them.");
            if (!prompt.Choose(session, ImagePath, cancellationToken))
            {
                throw new OperationCanceledException("The installer's options weren't chosen.");
            }
        }

        var result = session.Resolve(inner);
        if (result.Files.Count == 0)
        {
            throw new ModItException($"The options chosen for {config.ModuleName} install no files.");
        }

        var notes = new List<string> { $"Installed with its FOMOD installer ({result.Files.Count:N0} file(s) from the options chosen)." };
        if (result.Missing.Count > 0)
        {
            notes.Add($"The installer names {result.Missing.Count} file(s) or folder(s) that aren't in the archive: {string.Join(", ", result.Missing.Take(5))}{(result.Missing.Count > 5 ? ", …" : "")}.");
        }

        var plan = new InstallPlan
        {
            Rules = result.Files.Select(p => new MappingRule(fomod.Folder + p.Source, fomod.Root, p.Target)).ToList(),
            StripSingleTopFolder = false,
        };
        return (plan, notes);
    }

    /// <summary>Only a PNG, JPEG, GIF or BMP file of at most 12 MiB is shown (by its bytes, not its name).</summary>
    private static bool IsPicture(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 8 or > 12L * 1024 * 1024)
            {
                return false;
            }

            Span<byte> head = stackalloc byte[8];
            using var stream = info.OpenRead();
            stream.ReadExactly(head);
            return head[..4].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) // PNG
                   || head[..3].SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF }) // JPEG
                   || head[..4].SequenceEqual("GIF8"u8) // GIF
                   || head[..2].SequenceEqual("BM"u8); // BMP
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a file an installer asks about is in the game: "Active" when it's in the game's folder for that root (mods
    /// ModIt deployed are there too), else "Missing".
    /// </summary>
    private Func<string, string> FileStateIn(GameRow game, string rootId)
    {
        string? folder = null;
        try
        {
            if (Library.ListInstallations(game.Id).FirstOrDefault() is { } installation
                && JsonSerializer.Deserialize<Dictionary<string, string>>(installation.RootsJson) is { } roots)
            {
                folder = roots.GetValueOrDefault(rootId);
            }
        }
        catch (JsonException)
        {
        }

        return file => folder is not null && FomodSession.Clean(file) is { Length: > 0 } clean && File.Exists(Path.Combine(folder, clean)) ? "Active" : "Missing";
    }
}

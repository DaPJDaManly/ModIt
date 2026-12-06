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
    /// plan that installs exactly the chosen files into the installer's root, with the choices made. Recorded choices (from a
    /// modlist) are replayed without asking when they still fit the installer; otherwise the wizard opens with them filled in.
    /// </summary>
    private (InstallPlan Plan, IReadOnlyList<string> Notes, FomodChoices? Choices) FomodPlan(GameRow game, string root, IReadOnlyList<string> files,
        FomodInstall fomod, FomodChoices? replay, CancellationToken cancellationToken)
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

        var replayed = false;
        var notes = new List<string>();
        if (replay is not null && config.Steps.Count > 0)
        {
            var unmatched = session.Apply(replay);
            replayed = unmatched.Count == 0 && session.VisibleSteps().All(s => session.Problem(s) is null);
            if (!replayed)
            {
                notes.Add(unmatched.Count > 0
                    ? $"The recorded choices didn't all fit this version of the installer ({string.Join("; ", unmatched.Take(3))}), so they were asked again."
                    : "The recorded choices were incomplete for this version of the installer, so they were asked again.");
            }
        }

        if (config.Steps.Count > 0 && !replayed)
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

        notes.Insert(0, replayed
            ? $"Installed with its FOMOD installer, using the recorded choices ({result.Files.Count:N0} file(s))."
            : $"Installed with its FOMOD installer ({result.Files.Count:N0} file(s) from the options chosen).");
        if (result.Missing.Count > 0)
        {
            notes.Add($"The installer names {result.Missing.Count} file(s) or folder(s) that aren't in the archive: {string.Join(", ", result.Missing.Take(5))}{(result.Missing.Count > 5 ? ", …" : "")}.");
        }

        var plan = new InstallPlan
        {
            Rules = result.Files.Select(p => new MappingRule(fomod.Folder + p.Source, fomod.Root, p.Target)).ToList(),
            StripSingleTopFolder = false,
        };
        return (plan, notes, config.Steps.Count > 0 ? session.Choices() : null);
    }

    private static readonly JsonSerializerOptions ChoicesJson = new(JsonSerializerDefaults.Web);

    /// <summary>The choices as stored and as a modlist carries them (camelCase JSON: steps → groups → options).</summary>
    public static string ChoicesToJson(FomodChoices choices) => JsonSerializer.Serialize(choices, ChoicesJson);

    /// <summary>Choices read back; null when they're missing or not in that shape.</summary>
    public static FomodChoices? ChoicesFromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 1_000_000)
        {
            return null;
        }

        try
        {
            var choices = JsonSerializer.Deserialize<FomodChoices>(json, ChoicesJson);
            return choices?.Steps is null || choices.Steps.Any(s => s?.Step is null || s.Groups is null || s.Groups.Any(g => g?.Group is null || g.Options is null))
                ? null
                : choices;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void RecordChoices(long stagingId, FomodChoices? choices)
    {
        if (choices is not null)
        {
            Library.SetStagingChoices(stagingId, "fomod", ChoicesToJson(choices));
        }
    }

    /// <summary>The FOMOD choices recorded for a staged install, if it was installed with an installer's options.</summary>
    public FomodChoices? StagingFomodChoices(long stagingId) =>
        Library.GetStagingChoices(stagingId) is { Installer: "fomod" } recorded ? ChoicesFromJson(recorded.ChoicesJson) : null;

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

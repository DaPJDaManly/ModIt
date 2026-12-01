using System.Text;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.SkyrimSE;

/// <summary>
/// Reads another mod manager's mods for Skyrim SE, read-only, from the folder the user chose:
/// <list type="bullet">
/// <item>a Mod Organizer 2 instance (ModOrganizer.ini, mods/, profiles/&lt;name&gt;/modlist.txt, overwrite/): each profile's
/// mods in its order and enabled state, the overwrite folder (files tools made) last;</item>
/// <item>Vortex's mods (staging) folder (__vortex_staging_folder): every mod folder. Vortex keeps which mods are enabled,
/// and their order, in its own database, which isn't in that folder.</item>
/// </list>
/// ModIt installs each mod folder like an archive; the load order is worked out again from the plugins' masters.
/// </summary>
public static class ManagerFolders
{
    public const string Mo2Format = "Mod Organizer 2";
    public const string VortexFormat = "Vortex";
    public const string OverwriteName = "Overwrite (Mod Organizer)";

    /// <summary>Files the managers keep inside mod folders for themselves, not part of the mod.</summary>
    public static readonly string[] IgnoreFiles = ["meta.ini", "__folder_managed_by_vortex"];

    public static async Task<GameReadManagerFolderResult> ReadAsync(IHostApi host, string handle, CancellationToken cancellationToken)
    {
        var top = await host.ListAsync(handle, "", cancellationToken);
        bool Has(string name) => top.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (Has("ModOrganizer.ini"))
        {
            return await ReadMo2Async(host, handle, top, cancellationToken);
        }

        if (Has("__vortex_staging_folder"))
        {
            return await ReadVortexAsync(host, handle, top, cancellationToken);
        }

        throw new RpcErrorException(RpcErrorCodes.InvalidParams,
            "This isn't a Mod Organizer 2 instance (no ModOrganizer.ini) or Vortex's mods folder (no __vortex_staging_folder file). " +
            "Choose the instance folder from Mod Organizer's instance manager, or the folder set as Vortex's Mod Staging Folder.");
    }

    // ------------------------------------------------------------------ Mod Organizer 2

    private static async Task<GameReadManagerFolderResult> ReadMo2Async(IHostApi host, string handle, IReadOnlyList<string> top, CancellationToken cancellationToken)
    {
        var ini = ParseIni((await host.ReadTextAsync(handle, "ModOrganizer.ini", 1024 * 1024, cancellationToken)).Text);
        var game = ini.GetValueOrDefault("General/gameName") ?? "";
        if (game.Length > 0 && !game.Contains("Skyrim Special Edition", StringComparison.OrdinalIgnoreCase))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"This Mod Organizer instance is for {game}, not Skyrim Special Edition.");
        }

        var notes = new List<string>();
        foreach (var (key, standard) in new[] { ("Settings/mod_directory", "mods"), ("Settings/profiles_directory", "profiles"), ("Settings/overwrite_directory", "overwrite") })
        {
            if (ini.GetValueOrDefault(key) is { Length: > 0 } custom && !custom.Replace('\\', '/').TrimEnd('/').EndsWith("/" + standard, StringComparison.OrdinalIgnoreCase)
                && !custom.Equals("%BASE_DIR%/" + standard, StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"This instance keeps its {standard} folder somewhere else ({custom}); ModIt reads only the folder you chose, so those weren't found.");
            }
        }

        var mods = top.Contains("mods", StringComparer.OrdinalIgnoreCase) ? await host.ListAsync(handle, "mods", cancellationToken) : [];
        var modFolders = mods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var versions = await VersionsAsync(host, handle, mods, cancellationToken);
        var overwrite = top.Contains("overwrite", StringComparer.OrdinalIgnoreCase) && (await host.ListAsync(handle, "overwrite", cancellationToken)).Count > 0;

        var profiles = new List<ManagerProfileDto>();
        var profileNames = top.Contains("profiles", StringComparer.OrdinalIgnoreCase) ? await host.ListAsync(handle, "profiles", cancellationToken) : [];
        foreach (var name in profileNames)
        {
            var files = await host.ListAsync(handle, $"profiles/{name}", cancellationToken);
            if (!files.Contains("modlist.txt", StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = (await host.ReadTextAsync(handle, $"profiles/{name}/modlist.txt", 4 * 1024 * 1024, cancellationToken)).Text;
            var (list, missing) = ParseModList(text, modFolders);
            var profileMods = list.Select(m => new ManagerModDto(m.Name, "mods/" + m.Name, m.Enabled) { Version = versions.GetValueOrDefault(m.Name) }).ToList();
            if (overwrite)
            {
                profileMods.Add(new ManagerModDto(OverwriteName, "overwrite", true));
            }

            var profileNotes = new List<string>();
            if (missing > 0)
            {
                profileNotes.Add($"{missing} mod(s) in its list have no folder in mods, so they were skipped.");
            }

            profiles.Add(new ManagerProfileDto(name, profileMods) { Notes = profileNotes });
        }

        if (profiles.Count == 0)
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, "This Mod Organizer instance has no profiles with a mod list (profiles/<name>/modlist.txt).");
        }

        // The profile Mod Organizer last had open first.
        if (ini.GetValueOrDefault("General/selected_profile") is { } selected)
        {
            var name = selected.StartsWith("@ByteArray(", StringComparison.Ordinal) ? selected["@ByteArray(".Length..].TrimEnd(')') : selected;
            profiles = profiles.OrderByDescending(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        notes.Add("ModIt works out the plugin load order itself (masters first), so Mod Organizer's plugin order isn't copied.");
        if (overwrite)
        {
            notes.Add($"Files in Mod Organizer's overwrite folder (made by tools such as Nemesis or BodySlide) become the mod \"{OverwriteName}\", last in the list.");
        }

        return new GameReadManagerFolderResult(Mo2Format, profiles) { Notes = notes, IgnoreFiles = IgnoreFiles };
    }

    /// <summary>
    /// modlist.txt: one mod per line, highest priority first: "+Name" enabled, "-Name" disabled, "*Name" not managed by
    /// Mod Organizer (e.g. DLC), "#" comments; names ending "_separator" are just headings. Returned lowest priority first.
    /// </summary>
    public static (List<(string Name, bool Enabled)> Mods, int Missing) ParseModList(string text, IReadOnlySet<string> folders)
    {
        var result = new List<(string, bool)>();
        var missing = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 2 || line[0] is not ('+' or '-'))
            {
                continue;
            }

            var name = line[1..].Trim();
            if (name.Length == 0 || name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!folders.Contains(name))
            {
                missing++;
                continue;
            }

            result.Add((name, line[0] == '+'));
        }

        result.Reverse();
        return (result, missing);
    }

    /// <summary>Each mod's version from its meta.ini, when Mod Organizer recorded one.</summary>
    private static async Task<Dictionary<string, string>> VersionsAsync(IHostApi host, string handle, IReadOnlyList<string> mods, CancellationToken cancellationToken)
    {
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in mods.Chunk(500))
        {
            var reads = await host.ReadBytesManyAsync(handle, batch.Select(m => $"mods/{m}/meta.ini").ToList(), 0, 64 * 1024, cancellationToken);
            for (var i = 0; i < batch.Length; i++)
            {
                if (reads[i]?.Data is { } bytes && ParseIni(Encoding.UTF8.GetString(bytes)).GetValueOrDefault("General/version") is { Length: > 0 and <= 60 } v
                    && v.Trim('d') is { Length: > 0 } version && version != "0.0.0.0")
                {
                    versions[batch[i]] = version;
                }
            }
        }

        return versions;
    }

    /// <summary>A Qt-style .ini: "[Section]" then "key=value"; keys returned as "Section/key".</summary>
    public static Dictionary<string, string> ParseIni(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
            }
            else if (line.IndexOf('=') is > 0 and var eq && !line.StartsWith(';'))
            {
                result[$"{section}/{line[..eq].Trim()}"] = line[(eq + 1)..].Trim().Trim('"');
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ Vortex

    private static async Task<GameReadManagerFolderResult> ReadVortexAsync(IHostApi host, string handle, IReadOnlyList<string> top, CancellationToken cancellationToken)
    {
        var mods = new List<ManagerModDto>();
        foreach (var entry in top.Where(e => !e.StartsWith("__", StringComparison.Ordinal)).Order(StringComparer.OrdinalIgnoreCase))
        {
            if ((await host.ListAsync(handle, entry, cancellationToken)).Count > 0) // a folder with something in it
            {
                mods.Add(new ManagerModDto(entry, entry, true));
            }
        }

        if (mods.Count == 0)
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, "This Vortex mods folder has no mods in it.");
        }

        return new GameReadManagerFolderResult(VortexFormat, [new ManagerProfileDto("Vortex", mods)])
        {
            Notes =
            [
                "Vortex keeps which mods are enabled, and their order, in its own database, not in this folder: every mod is imported, enabled. Disable the ones you didn't use.",
                "ModIt works out the plugin load order itself (masters first).",
            ],
            IgnoreFiles = IgnoreFiles,
        };
    }
}

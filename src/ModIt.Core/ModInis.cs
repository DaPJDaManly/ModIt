using System.Text;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>An INI file of a mod in a modlist. <see cref="RelPath"/>: its place under the root <see cref="RootId"/>.</summary>
public sealed record ModIni(string Mod, string RootId, string RelPath);

/// <summary>An INI file opened to edit. <see cref="Note"/>: what to know before editing it (e.g. another mod replaces it).</summary>
public sealed record OpenedIni(ModIni Ini, string Path, string Text, string? Note)
{
    internal byte[] Hash { get; init; } = [];

    /// <summary>The file its text came from: the game's own copy when the game changed it.</summary>
    internal string Source { get; init; } = "";

    internal Encoding Encoding { get; init; } = Encoding.UTF8;

    internal byte[] Mark { get; init; } = [];
}

/// <summary>The INI files of a modlist's mods: listed, opened and saved in its mods folder, from where deploying puts them in the game.</summary>
public sealed partial class ModItApp
{
    private const int LargestIni = 1024 * 1024;

    /// <summary>Whether the game's modlists have a mods folder, where files can be edited per modlist.</summary>
    public bool CanEditInis(string gameId) => LayoutOf(ResolveGame(gameId)).ModsFolder is not null;

    /// <summary>The INI files of every mod in the modlist, also of mods that are turned off.</summary>
    public IReadOnlyList<ModIni> ModInis(string gameId, string profileName)
    {
        if (!CanEditInis(gameId))
        {
            return [];
        }

        var profile = ResolveProfile(gameId, profileName);
        var mods = Library.ListProfileMods(profile.Id).Where(m => m.ModName != GeneratedModName).ToDictionary(m => m.StagingId, m => m.ModName);
        return Library.ListProfileFilesEnding(profile.Id, ".ini")
            .Where(f => mods.ContainsKey(f.StagingId) && !NotAModFile().IsMatch(Path.GetFileName(f.RelPath)))
            .Select(f => new ModIni(mods[f.StagingId], f.RootId, f.RelPath))
            .OrderBy(i => Path.GetFileName(i.RelPath), StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Mod, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.RelPath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public OpenedIni OpenIni(string gameId, string profileName, ModIni ini)
    {
        var profile = ResolveProfile(gameId, profileName);
        var (row, file, path, _) = FindIni(gameId, profile, ini);
        var notes = new List<string>();
        var winner = Library.ListProfileFilesEnding(profile.Id, ".ini").Where(f => f.RootId == ini.RootId && f.PathKey == file.PathKey)
            .Select(f => Library.ListProfileMods(profile.Id).First(m => m.StagingId == f.StagingId)).Where(m => m.Enabled).MaxBy(m => m.Priority);
        if (!row.Enabled)
        {
            notes.Add("This mod is turned off, so the game doesn't use this file.");
        }
        else if (winner is not null && winner.ModId != row.ModId)
        {
            notes.Add($"\"{winner.ModName}\" replaces this file, so the game uses that mod's instead.");
        }

        var source = path;
        if (LiveIni(profile, row, file) is { } live && Hashing.Equal(HashOf(path), live.File.Xxh128) && !Hashing.Equal(HashOf(live.Path), live.File.Xxh128))
        {
            source = live.Path; // saving must not undo what was changed in the game
            notes.Add("Shows the game's own copy, which changed after the last deploy.");
        }

        var bytes = ReadIni(source);
        var (text, encoding, mark) = Decode(bytes);
        return new OpenedIni(ini, path, text, notes.Count == 0 ? null : string.Join(" ", notes))
        {
            Hash = Hash(bytes), Source = source, Encoding = encoding, Mark = mark,
        };
    }

    /// <summary>
    /// Saves an edited INI file in the modlist's mods folder, in its own encoding and line endings; the next deploy puts it
    /// in the game. Refused when the file changed since it was opened. Returns it as it is now.
    /// </summary>
    public OpenedIni SaveIni(string gameId, string profileName, OpenedIni opened, string text, CancellationToken cancellationToken = default)
    {
        var profile = ResolveProfile(gameId, profileName);
        using (InstallationLock.Acquire(Paths, Library.GetInstallation(profile.InstallationId).Uid, LockTimeout))
        {
            var (row, file, path, ownFolder) = FindIni(gameId, profile, opened.Ini);
            if (!Hashing.Equal(HashOf(opened.Source), opened.Hash))
            {
                throw new ModItException("This file changed outside ModIt since you opened it. Copy your changes, then close it and open it again.");
            }

            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var newLine = opened.Text.Contains('\n', StringComparison.Ordinal) && !opened.Text.Contains("\r\n", StringComparison.Ordinal) ? "\n" : "\r\n";
            byte[] bytes;
            try
            {
                bytes = [.. opened.Mark, .. opened.Encoding.GetBytes(lines.Replace("\n", newLine, StringComparison.Ordinal))];
            }
            catch (EncoderFallbackException)
            {
                throw new ModItException("This file can't hold one of the characters you typed. Use plain letters, digits and signs.");
            }

            var live = opened.Source == path ? null : LiveIni(profile, row, file);
            WriteIni(path, bytes);
            if (live is { } l && Hashing.Equal(Hash(bytes), l.File.Xxh128))
            {
                WriteIni(l.Path, bytes); // back to what was deployed: a deploy would see nothing to do
            }

            if (ownFolder is not null && FolderAdditions(ResolveGame(gameId), profile, Library.ListProfileMods(profile.Id)).Any(a => a.Folder == ownFolder))
            {
                AddFolderFiles(gameId, profileName, ownFolder, cancellationToken); // a folder of the user's own: its mod follows
            }
        }

        return OpenIni(gameId, profileName, opened.Ini);
    }

    /// <summary>The mod, its stored file and where the modlist's copy is; the folder's name when it's one the user made.</summary>
    private (ProfileModRow Row, StagingFileRow File, string Path, string? OwnFolder) FindIni(string gameId, ProfileRow profile, ModIni ini)
    {
        var game = ResolveGame(gameId);
        var row = Library.ListProfileMods(profile.Id).FirstOrDefault(m => m.ModName == ini.Mod);
        var file = row is null ? null : Library.ListProfileFilesEnding(profile.Id, ".ini").FirstOrDefault(f => f.StagingId == row.StagingId && f.RootId == ini.RootId && f.PathKey == PathKeys.For(ini.RelPath));
        if (row is null || file is null || LayoutOf(game).ModsFolder is not { } modsName)
        {
            throw new ModItException($"{Path.GetFileName(ini.RelPath)} isn't in this modlist any more.");
        }

        if (ModFoldersOf(profile).TryGetValue(row.StagingUid, out var folder))
        {
            var path = Inside(folder, $"{file.RootId}/{file.RelPath}");
            if (IsPlainFile(path))
            {
                return (row, file, path, null);
            }
        }
        else
        {
            var own = Inside(Inside(ModlistDirectory(game, Library.GetInstallation(profile.InstallationId), profile), modsName), SafeName(row.ModName));
            foreach (var path in new[] { Inside(own, $"{file.RootId}/{file.RelPath}"), Inside(own, file.RelPath) })
            {
                if (!File.Exists(Path.Combine(own, ModMarker)) && IsPlainFile(path))
                {
                    return (row, file, path, Path.GetFileName(own));
                }
            }
        }

        throw new ModItException($"{Path.GetFileName(ini.RelPath)} isn't in the mod's folder. Deploy, or use Open mods folder to look.");
    }

    private static bool IsPlainFile(string path) => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    /// <summary>The game's own copy of a mod's file, when this modlist is deployed and that mod's is the one in the game.</summary>
    private (string Path, DeployedFileRow File)? LiveIni(ProfileRow profile, ProfileModRow row, StagingFileRow file)
    {
        if (Library.FindDeployment(profile.InstallationId)?.ProfileId != profile.Id ||
            Library.GetDeployedFiles(profile.InstallationId).FirstOrDefault(f => f.StagingId == row.StagingId && f.RootId == file.RootId && f.PathKey == file.PathKey) is not { } deployed ||
            !RootsOf(Library.GetInstallation(profile.InstallationId)).TryGetValue(file.RootId, out var root))
        {
            return null;
        }

        var path = Inside(root, deployed.RelPath);
        return IsPlainFile(path) ? (path, deployed) : null;
    }

    private static byte[] Hash(byte[] bytes)
    {
        var hash = new System.IO.Hashing.XxHash128();
        hash.Append(bytes);
        return hash.GetHashAndReset();
    }

    private static byte[] HashOf(string path) => Hash(ReadIni(path));

    private static byte[] ReadIni(string path)
    {
        try
        {
            return new FileInfo(path).Length > LargestIni
                ? throw new ModItException($"{Path.GetFileName(path)} is too large to edit here. Open it in another editor from the mods folder.")
                : File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModItException($"ModIt can't read {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>Written whole or not at all, and never into a stored copy it may be linked to.</summary>
    private void WriteIni(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Paths.TempDir);
        var temp = Path.Combine(Paths.TempDir, $"ini-{Ids.New()}.tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            {
                Platform.DeleteFileKeepingLinks(path);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModItException($"ModIt can't save {Path.GetFileName(path)}: {ex.Message}");
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>UTF-8 or UTF-16 by its mark, else UTF-8 when it is that, else one byte per character, so every byte comes back as it was.</summary>
    private static (string Text, Encoding Encoding, byte[] Mark) Decode(byte[] bytes)
    {
        foreach (var marked in new Encoding[] { new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) })
        {
            var mark = marked.GetPreamble();
            if (bytes.AsSpan().StartsWith(mark))
            {
                try
                {
                    return (marked.GetString(bytes, mark.Length, bytes.Length - mark.Length), marked, mark);
                }
                catch (DecoderFallbackException)
                {
                    break;
                }
            }
        }

        try
        {
            var utf8 = new UTF8Encoding(false, true);
            return (utf8.GetString(bytes), utf8, []);
        }
        catch (DecoderFallbackException)
        {
            var single = Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return (single.GetString(bytes), single, []);
        }
    }
}

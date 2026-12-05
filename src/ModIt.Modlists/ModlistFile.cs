using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ModIt.Modlists;

public sealed class ModlistFormatException(string message) : Exception(message);

/// <summary>
/// Reads and writes .mwlist files: plain UTF-8 JSON, or a zip container with modlist.json (MODLIST_FORMAT.md §2).
/// Modlists come from other people, so reading validates strictly and enforces size limits.
/// </summary>
public static partial class ModlistFile
{
    public const string FormatVersion = "0.1";
    public const string Extension = ".mwlist";
    public const long MaxFileBytes = 32L * 1024 * 1024;
    public const int MaxMods = 10_000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,

        // Duplicate names are rejected while reading (a JsonException), everywhere: otherwise a free-form part such as a
        // source reference holds them and throws ArgumentException later, the first time one of its properties is read.
        AllowDuplicateProperties = false,
    };

    private static readonly JsonSerializerOptions Canonical = new(Json) { WriteIndented = false };

    public static Modlist Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("Modlist file not found.", path);
        }

        if (info.Length > MaxFileBytes)
        {
            throw new ModlistFormatException($"The file is {info.Length:N0} bytes; modlists are limited to {MaxFileBytes:N0}.");
        }

        return Parse(File.ReadAllBytes(path));
    }

    public static Modlist Parse(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
        {
            bytes = ReadFromContainer(bytes);
        }

        Modlist? list;
        try
        {
            list = JsonSerializer.Deserialize<Modlist>(bytes, Json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new ModlistFormatException("This isn't a valid modlist: " + ex.Message);
        }

        if (list is null)
        {
            throw new ModlistFormatException("The modlist is empty.");
        }

        List<string> problems;
        try
        {
            problems = Validate(list).ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException)
        {
            // Free-form JSON parts (source references, extensions) with the wrong types or invalid text.
            throw new ModlistFormatException("The modlist is invalid: " + ex.Message);
        }

        if (problems.Count > 0)
        {
            throw new ModlistFormatException("The modlist is invalid: " + string.Join("; ", problems.Take(10)) + (problems.Count > 10 ? "; …" : ""));
        }

        return list;
    }

    private static byte[] ReadFromContainer(byte[] zipBytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
            var entry = zip.GetEntry("modlist.json") ?? throw new ModlistFormatException("The modlist container has no modlist.json.");
            if (entry.Length > MaxFileBytes)
            {
                throw new ModlistFormatException("modlist.json is too large.");
            }

            using var stream = entry.Open();
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new ModlistFormatException("The modlist container is not a valid zip: " + ex.Message);
        }
    }

    public static void Write(Modlist list, string path)
    {
        var problems = Validate(list);
        if (problems.Count > 0)
        {
            throw new ModlistFormatException("Refusing to write an invalid modlist: " + string.Join("; ", problems));
        }

        var temp = path + ".tmp";
        File.WriteAllBytes(temp, ToBytes(list));
        File.Move(temp, path, overwrite: true);
    }

    public static byte[] ToBytes(Modlist list) => JsonSerializer.SerializeToUtf8Bytes(list, Json);

    /// <summary>Limits for files shared inside a modlist container (small settings files, not mods).</summary>
    public const long MaxSharedFileBytes = 4L * 1024 * 1024;

    public const long MaxSharedTotalBytes = 24L * 1024 * 1024;

    public const int MaxSharedFiles = 2000;

    /// <summary>
    /// Writes the modlist as a zip container: modlist.json plus small files to recreate with it (e.g. game options and
    /// mod configs), each stored as "files/&lt;name&gt;" with a relative, '/'-separated name.
    /// </summary>
    public static void WriteContainer(Modlist list, string path, IReadOnlyList<(string Name, byte[] Bytes)> files)
    {
        var problems = Validate(list);
        if (problems.Count > 0)
        {
            throw new ModlistFormatException("Refusing to write an invalid modlist: " + string.Join("; ", problems));
        }

        if (files.Count > MaxSharedFiles || files.Sum(f => (long)f.Bytes.Length) > MaxSharedTotalBytes || files.Any(f => f.Bytes.Length > MaxSharedFileBytes || !SafeName(f.Name)))
        {
            throw new ModlistFormatException("The files to share are too many, too large, or have unsafe names.");
        }

        var temp = path + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("modlist.json", CompressionLevel.Optimal).Open())
            {
                s.Write(ToBytes(list));
            }

            foreach (var (name, bytes) in files)
            {
                using var s = zip.CreateEntry("files/" + name, CompressionLevel.Optimal).Open();
                s.Write(bytes);
            }
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The files shared in a modlist container (none for a plain modlist), checked against the limits and for safe names.</summary>
    public static IReadOnlyList<(string Name, byte[] Bytes)> ReadFiles(string path)
    {
        var result = new List<(string, byte[])>();
        using var stream = File.OpenRead(path);
        if (stream.ReadByte() != 'P' || stream.ReadByte() != 'K')
        {
            return result;
        }

        stream.Position = 0;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            long total = 0;
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("files/", StringComparison.Ordinal) && !e.FullName.EndsWith('/')))
            {
                var name = entry.FullName["files/".Length..];
                total += entry.Length;
                if (!SafeName(name) || entry.Length > MaxSharedFileBytes || total > MaxSharedTotalBytes || result.Count >= MaxSharedFiles)
                {
                    throw new ModlistFormatException($"The modlist's shared files are too large or have unsafe names ({name}).");
                }

                using var s = entry.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                if (ms.Length > MaxSharedFileBytes)
                {
                    throw new ModlistFormatException($"A shared file is larger than it says ({name}).");
                }

                result.Add((name, ms.ToArray()));
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ModlistFormatException("The modlist container is not a valid zip: " + ex.Message);
        }

        return result;
    }

    private static bool SafeName(string name) =>
        name.Length is > 0 and <= 260 && !name.Contains('\\') && !name.Contains(':') && !name.StartsWith('/')
        && name.Split('/').All(part => part.Length > 0 && part is not "." and not ".." && part.All(c => !char.IsControl(c)));

    /// <summary>"sha256:&lt;hex&gt;" over the compact serialization; used for the revision chain.</summary>
    public static string Hash(Modlist list) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(list, Canonical)));

    public static IReadOnlyList<string> Validate(Modlist list)
    {
        var problems = new List<string>();
        if (list.Format != "mwlist")
        {
            problems.Add($"format '{Cut(list.Format)}' is not 'mwlist'");
        }

        var major = list.FormatVersion.Split('.')[0];
        if (major != FormatVersion.Split('.')[0])
        {
            problems.Add($"format version {Cut(list.FormatVersion)} is not supported (this ModIt reads {FormatVersion})");
        }

        if (!Guid.TryParse(list.Id, out _))
        {
            problems.Add("id must be a UUID");
        }

        if (list.Revision < 1)
        {
            problems.Add("revision must be 1 or greater");
        }

        if (list.PreviousRevisionHash is { } prev && !HashPattern().IsMatch(prev))
        {
            problems.Add("previousRevisionHash must look like sha256:<64 hex>");
        }

        if (string.IsNullOrWhiteSpace(list.Name) || list.Name.Length > 200)
        {
            problems.Add("name must be 1–200 characters");
        }

        if (list.Summary is { Length: > 4000 })
        {
            problems.Add("summary is too long");
        }

        if (!GameKeyPattern().IsMatch(list.Game.Id))
        {
            problems.Add($"game id '{Cut(list.Game.Id)}' is invalid");
        }

        if (list.Mode is not ("exact" or "flexible"))
        {
            problems.Add($"mode '{Cut(list.Mode)}' must be exact or flexible");
        }

        if (list.Mods.Count > MaxMods)
        {
            problems.Add($"too many mods ({list.Mods.Count:N0}; limit {MaxMods:N0})");
        }

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in list.Mods)
        {
            var where = $"mod '{Cut(mod.Key)}'";
            if (!KeyPattern().IsMatch(mod.Key))
            {
                problems.Add($"{where}: key may only contain letters, digits, '.', '_' and '-'");
            }

            if (!keys.Add(mod.Key))
            {
                problems.Add($"{where}: duplicate key");
            }

            if (string.IsNullOrWhiteSpace(mod.Version) || mod.Version.Length > 64)
            {
                problems.Add($"{where}: version is missing or too long");
            }

            if (mod.VersionPolicy is not (null or "exact" or "compatible" or "latest"))
            {
                problems.Add($"{where}: unknown versionPolicy");
            }

            if (mod.Files.Count is 0 or > 8)
            {
                problems.Add($"{where}: needs 1–8 files");
            }

            foreach (var f in mod.Files)
            {
                if (f.Hashes?.Sha256 is not { } sha)
                {
                    // A starter entry: allowed only for the newest file from a source that can download it.
                    var policy = mod.VersionPolicy ?? (list.Mode == "exact" ? "exact" : "latest");
                    if (policy != "latest" || !f.Sources.Any(s => s["package"] is not null))
                    {
                        problems.Add($"{where}: sha256 is missing (only a 'latest' file with a source package may leave it out)");
                    }
                }
                else if (!Sha256Pattern().IsMatch(sha))
                {
                    problems.Add($"{where}: sha256 must be 64 hex characters");
                }

                if (f.Size < 0)
                {
                    problems.Add($"{where}: negative size");
                }

                if (f.FileName.Length is 0 or > 255 || f.FileName.IndexOfAny(['/', '\\', ':']) >= 0)
                {
                    problems.Add($"{where}: fileName must be a plain file name");
                }

                if (f.Sources.Count > 8)
                {
                    problems.Add($"{where}: too many sources");
                }

                foreach (var s in f.Sources)
                {
                    if (s["source"] is not System.Text.Json.Nodes.JsonValue v || !v.TryGetValue<string>(out var name) || name.Length is 0 or > 100)
                    {
                        problems.Add($"{where}: every source needs a 'source' name");
                    }
                }
            }
        }

        foreach (var dep in list.Mods.SelectMany(m => m.Dependencies))
        {
            if (!keys.Contains(dep.Key))
            {
                problems.Add($"dependency on '{Cut(dep.Key)}' which isn't in the list");
            }
        }

        foreach (var key in list.Order?.AssetPriority ?? [])
        {
            if (!keys.Contains(key))
            {
                problems.Add($"order refers to unknown mod '{Cut(key)}'");
            }
        }

        return problems;
    }

    private static string Cut(string? s) => s is null ? "" : s.Length <= 60 ? s : s[..60] + "…";

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,128}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9.-]{0,63}:[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex GameKeyPattern();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex(@"^sha256:[0-9a-f]{64}$")]
    private static partial Regex HashPattern();
}

public enum ModChange
{
    Added,
    Removed,
    VersionChanged,
    EnabledChanged,
}

public sealed record ModDifference(string Key, ModChange Change, string? OldVersion, string? NewVersion, bool? OldEnabled, bool? NewEnabled);

public sealed record ModlistDiff(IReadOnlyList<ModDifference> Changes, bool OrderChanged)
{
    public bool Identical => Changes.Count == 0 && !OrderChanged;
}

/// <summary>Compares two modlists ("what changed from A to B").</summary>
public static class ModlistDiffer
{
    public static ModlistDiff Diff(Modlist from, Modlist to)
    {
        var a = from.Mods.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);
        var b = to.Mods.ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);
        var changes = new List<ModDifference>();
        foreach (var (key, mod) in b.Where(kv => !a.ContainsKey(kv.Key)).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            changes.Add(new ModDifference(key, ModChange.Added, null, mod.Version, null, mod.Enabled));
        }

        foreach (var (key, mod) in a.Where(kv => !b.ContainsKey(kv.Key)).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            changes.Add(new ModDifference(key, ModChange.Removed, mod.Version, null, mod.Enabled, null));
        }

        foreach (var (key, oldMod) in a.Where(kv => b.ContainsKey(kv.Key)).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var newMod = b[key];
            if (!string.Equals(oldMod.Version, newMod.Version, StringComparison.Ordinal))
            {
                changes.Add(new ModDifference(key, ModChange.VersionChanged, oldMod.Version, newMod.Version, oldMod.Enabled, newMod.Enabled));
            }
            else if (oldMod.Enabled != newMod.Enabled)
            {
                changes.Add(new ModDifference(key, ModChange.EnabledChanged, oldMod.Version, newMod.Version, oldMod.Enabled, newMod.Enabled));
            }
        }

        var common = new HashSet<string>(a.Keys.Intersect(b.Keys, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var orderA = (from.Order?.AssetPriority ?? from.Mods.OrderBy(m => m.Priority).Select(m => m.Key)).Where(common.Contains);
        var orderB = (to.Order?.AssetPriority ?? to.Mods.OrderBy(m => m.Priority).Select(m => m.Key)).Where(common.Contains);
        return new ModlistDiff(changes, !orderA.SequenceEqual(orderB, StringComparer.OrdinalIgnoreCase));
    }
}

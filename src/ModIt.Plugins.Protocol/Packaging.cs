using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModIt.Plugins.Protocol;

/// <summary>
/// A publisher (or registry) signing key: ECDSA P-256. The private half stays with its owner (offline for the
/// registry root key); only the public key (SPKI, base64) is ever published. Signatures are IEEE P1363, SHA-256.
/// </summary>
public sealed record SigningKey(string Kind, string PublicKey, string? PrivateKey)
{
    public const string KindName = "modit-signing-key";

    public static SigningKey Generate()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new SigningKey(KindName, Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()));
    }

    public static SigningKey Load(string path)
    {
        var key = JsonSerializer.Deserialize<SigningKey>(File.ReadAllText(path), Packaging.Json) ?? throw new InvalidDataException("Empty key file.");
        return key.Kind == KindName ? key : throw new InvalidDataException("Not a ModIt signing key file.");
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Packaging.Json));

    public SigningKey PublicOnly() => this with { PrivateKey = null };

    /// <summary>Short, stable identifier of a public key (first 16 hex chars of SHA-256 over the SPKI bytes).</summary>
    public string KeyId => Packaging.KeyId(PublicKey);

    public byte[] Sign(byte[] data)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(PrivateKey ?? throw new InvalidOperationException("This key file has no private key.")), out _);
        return ecdsa.SignData(data, HashAlgorithmName.SHA256);
    }
}

/// <summary>package.json inside a .mitplugin: what the package contains, and who signed it.</summary>
public sealed record PackageIndex(int FormatVersion, string PluginId, string Version, string? PublisherKey, IReadOnlyList<PackageFile> Files);

public sealed record PackageFile(string Path, string Sha256, long Size);

public sealed record PackageVerification(PackageIndex? Index, bool Signed, string? PublisherKeyId, IReadOnlyList<string> Problems)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// The .mitplugin format: a zip of the plugin folder plus package.json (SHA-256 and size of every file) and, when
/// signed, package.sig (the publisher's signature over package.json). Verification fails on any missing, extra or
/// changed file, so a signed package can't be altered after signing.
/// </summary>
public static class Packaging
{
    public const string IndexFile = "package.json";
    public const string SignatureFile = "package.sig";
    public const string Extension = ".mitplugin";
    public const int MaxEntries = 2000;
    public const long MaxTotalBytes = 512L * 1024 * 1024;

    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static string KeyId(string publicKeyBase64) =>
        Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(publicKeyBase64)))[..16];

    public static bool VerifySignature(string publicKeyBase64, byte[] data, byte[] signature)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Packs a built plugin folder (with plugin.json) into a .mitplugin, signed when a key is given.</summary>
    public static PackageIndex Pack(string pluginDirectory, string outputFile, SigningKey? key)
    {
        var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(pluginDirectory, "plugin.json")));
        var problems = ManifestValidator.Validate(manifest);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("plugin.json is invalid: " + string.Join("; ", problems));
        }

        var files = Directory.EnumerateFiles(pluginDirectory, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Rel: Path.GetRelativePath(pluginDirectory, f).Replace('\\', '/')))
            .Where(f => f.Rel is not IndexFile and not SignatureFile)
            .OrderBy(f => f.Rel, StringComparer.Ordinal)
            .Select(f => new PackageFile(f.Rel, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f.Full))), new FileInfo(f.Full).Length))
            .ToList();
        var index = new PackageIndex(1, manifest.Id, manifest.Version, key?.PublicKey, files);
        var indexBytes = JsonSerializer.SerializeToUtf8Bytes(index, Json);

        using var zip = ZipFile.Open(outputFile, ZipArchiveMode.Create);
        foreach (var f in files)
        {
            zip.CreateEntryFromFile(Path.Combine(pluginDirectory, f.Path), f.Path, CompressionLevel.Optimal);
        }

        Write(zip, IndexFile, indexBytes);
        if (key is not null)
        {
            Write(zip, SignatureFile, Encoding.ASCII.GetBytes(Convert.ToBase64String(key.Sign(indexBytes))));
        }

        return index;
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(bytes);
    }

    /// <summary>
    /// Extracts a .mitplugin into an empty folder, refusing anything unsafe: absolute or parent paths, drive or
    /// stream names (':'), duplicate names (case-insensitive), too many entries or too much data.
    /// </summary>
    public static void ExtractSafely(string packageFile, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        var root = Path.GetFullPath(targetDirectory) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(packageFile);
        if (zip.Entries.Count > MaxEntries)
        {
            throw new InvalidDataException("The plugin package has too many files.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
            {
                continue; // directory entry
            }

            if (name.Length == 0 || name.Length > 260 || name.StartsWith('/') || name.Contains(':', StringComparison.Ordinal) || name.Any(char.IsControl) ||
                name.Split('/').Any(s => s is "" or "." or "..") || !seen.Add(name))
            {
                throw new InvalidDataException($"The plugin package contains an unsafe or duplicate path '{name}'.");
            }

            total += entry.Length;
            if (total > MaxTotalBytes)
            {
                throw new InvalidDataException("The plugin package is too large.");
            }

            var target = Path.GetFullPath(Path.Combine(targetDirectory, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The plugin package path '{name}' escapes its folder.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = File.Create(target);
            var copied = CopyLimited(input, output, entry.Length);
            if (copied != entry.Length)
            {
                throw new InvalidDataException($"'{name}' in the plugin package is corrupt.");
            }
        }
    }

    private static long CopyLimited(Stream input, Stream output, long expected)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > expected)
            {
                throw new InvalidDataException("A file in the plugin package is larger than it claims.");
            }

            output.Write(buffer, 0, read);
        }

        return total;
    }

    /// <summary>Checks an extracted package folder: every file listed with the right hash, nothing extra, signature valid.</summary>
    public static PackageVerification Verify(string directory)
    {
        var problems = new List<string>();
        var indexPath = Path.Combine(directory, IndexFile);
        if (!File.Exists(indexPath))
        {
            return new PackageVerification(null, false, null, ["The package has no package.json (not a .mitplugin package)."]);
        }

        var indexBytes = File.ReadAllBytes(indexPath);
        PackageIndex? index;
        try
        {
            index = JsonSerializer.Deserialize<PackageIndex>(indexBytes, Json);
            if (index is not null)
            {
                ProtocolJson.EnsureNoNulls(index);
            }
        }
        catch (JsonException)
        {
            index = null;
        }

        if (index is null || index.FormatVersion != 1 || index.Files is null)
        {
            return new PackageVerification(null, false, null, ["package.json is invalid or of an unsupported version."]);
        }

        var listed = new Dictionary<string, PackageFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in index.Files)
        {
            if (!listed.TryAdd(f.Path, f))
            {
                problems.Add($"'{f.Path}' is listed twice.");
            }
        }

        foreach (var full in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(directory, full).Replace('\\', '/');
            if (rel is IndexFile or SignatureFile)
            {
                continue;
            }

            if (!listed.Remove(rel, out var expected))
            {
                problems.Add($"'{rel}' isn't listed in package.json (added after packing).");
            }
            else if (new FileInfo(full).Length != expected.Size || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(full))), expected.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"'{rel}' was changed after packing.");
            }
        }

        problems.AddRange(listed.Keys.Select(missing => $"'{missing}' is missing."));

        try
        {
            var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(directory, "plugin.json")));
            if (manifest.Id != index.PluginId || manifest.Version != index.Version)
            {
                problems.Add("plugin.json doesn't match package.json (id or version).");
            }
        }
        catch (Exception ex) when (ex is ManifestException or IOException)
        {
            problems.Add("plugin.json is missing or invalid: " + ex.Message);
        }

        var signed = false;
        string? keyId = null;
        var sigPath = Path.Combine(directory, SignatureFile);
        if (index.PublisherKey is { } publicKey)
        {
            keyId = SafeKeyId(publicKey);
            byte[]? signature = null;
            try
            {
                signature = File.Exists(sigPath) ? Convert.FromBase64String(File.ReadAllText(sigPath).Trim()) : null;
            }
            catch (FormatException)
            {
            }

            if (signature is null || keyId is null || !VerifySignature(publicKey, indexBytes, signature))
            {
                problems.Add("The package signature is missing or invalid.");
            }
            else
            {
                signed = true;
            }
        }
        else if (File.Exists(sigPath))
        {
            problems.Add("The package has a signature but names no publisher key.");
        }

        return new PackageVerification(index, signed, signed ? keyId : null, problems);
    }

    private static string? SafeKeyId(string publicKey)
    {
        try
        {
            return KeyId(publicKey);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

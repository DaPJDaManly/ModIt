using ModIt.Plugins.Protocol;

namespace ModIt.Cli;

/// <summary>Tools for plugin authors and the registry maintainer: signing keys, packaging, verification, index signing.</summary>
internal static class PluginTools
{
    public static int Run(ParsedArgs a, TextWriter o)
    {
        switch ((a.Arg(0), a.Arg(1)))
        {
            case ("plugin", "keygen"):
            {
                var path = a.Require("out");
                if (File.Exists(path))
                {
                    throw new UsageException($"'{path}' already exists; refusing to overwrite a key.");
                }

                var key = SigningKey.Generate();
                key.Save(path);
                o.WriteLine($"Signing key {key.KeyId} written to {path}.");
                o.WriteLine("Keep this file private and backed up. Share only the public key:");
                o.WriteLine(key.PublicKey);
                return 0;
            }

            case ("plugin", "pack"):
            {
                var dir = a.Arg(2);
                var outFile = a.Require("out");
                var key = a.Get("key") is { } keyPath ? SigningKey.Load(keyPath) : null;
                if (File.Exists(outFile))
                {
                    File.Delete(outFile);
                }

                var index = Packaging.Pack(dir, outFile, key);
                o.WriteLine($"{index.PluginId} {index.Version}: {index.Files.Count} file(s) → {outFile}");
                o.WriteLine(key is null ? "Unsigned (users will see 'Unsigned')." : $"Signed with key {key.KeyId}.");
                return 0;
            }

            case ("plugin", "verify"):
            {
                var temp = Path.Combine(Path.GetTempPath(), "modit-verify-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Packaging.ExtractSafely(a.Arg(2), temp);
                    var v = Packaging.Verify(temp);
                    o.WriteLine(v.Index is null ? "Not a ModIt plugin package." : $"{v.Index.PluginId} {v.Index.Version}, {v.Index.Files.Count} file(s)");
                    o.WriteLine(v.Signed ? $"Signature: valid (publisher key {v.PublisherKeyId})" : "Signature: none");
                    foreach (var p in v.Problems)
                    {
                        o.WriteLine("problem: " + p);
                    }

                    return v.Ok ? 0 : 2;
                }
                finally
                {
                    if (Directory.Exists(temp))
                    {
                        Directory.Delete(temp, recursive: true);
                    }
                }
            }

            case ("registry", "sign"):
            {
                var indexPath = a.Arg(2);
                var key = SigningKey.Load(a.Require("key"));
                var bytes = File.ReadAllBytes(indexPath);
                var index = RegistryIndex.Parse(bytes); // refuse to sign something the app can't read
                if (index.Expires <= index.GeneratedAt)
                {
                    throw new UsageException("The index expires before it was generated.");
                }

                File.WriteAllText(indexPath + ".sig", Convert.ToBase64String(key.Sign(bytes)));
                o.WriteLine($"Signed {indexPath} ({index.Plugins.Count} plugin(s), {index.Revoked.Plugins.Count + index.Revoked.PublisherKeys.Count} revocation(s)) with key {key.KeyId}.");
                return 0;
            }

            default:
                throw new UsageException("Unknown plugin/registry command. Run 'modit help'.");
        }
    }
}

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModIt.Archives;
using ModIt.Game.Minecraft;
using ModIt.Game.SkyrimSE;
using ModIt.Modlists;
using ModIt.Plugins.Protocol;
using ModIt.Source.Modrinth;
using ModIt.Source.Thunderstore;

namespace ModIt.Fuzz.Tests;

/// <summary>
/// Mutation fuzzing of every parser that reads untrusted input (files from the internet, messages from plugins).
/// Each target starts from valid seeds and applies random byte/structure mutations with a fixed seed (reproducible;
/// set MODIT_FUZZ_ITERATIONS to run longer, MODIT_FUZZ_SEEDS to hunt across many seeds, MODIT_FUZZ_SEED to reproduce one). A parser may reject input only with its documented exception types;
/// anything else (NullReferenceException, IndexOutOfRange, hangs, writes outside the target folder) is a bug.
/// </summary>
public sealed class ParserFuzzTests : IDisposable
{
    private static readonly int Iterations = int.TryParse(Environment.GetEnvironmentVariable("MODIT_FUZZ_ITERATIONS"), out var n) ? n : 1500;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "fuzz-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------ mutation engine

    private static readonly string[] JsonTokens = ["null", "[]", "{}", "\"\"", "-1", "1e309", "true", "\"\\u0000\"", "[null]", "{\"a\":null}", "99999999999999999999", "\"..\\\\..\""];

    private static byte[] Mutate(Random rng, byte[] seed)
    {
        var data = seed.ToList();
        var count = rng.Next(1, 6);
        for (var i = 0; i < count; i++)
        {
            switch (rng.Next(7))
            {
                case 0 when data.Count > 0: // flip a byte
                    data[rng.Next(data.Count)] = (byte)rng.Next(256);
                    break;
                case 1 when data.Count > 0: // truncate
                {
                    var at = rng.Next(data.Count);
                    data.RemoveRange(at, data.Count - at);
                    break;
                }
                case 2: // insert random bytes
                    data.InsertRange(rng.Next(data.Count + 1), Enumerable.Range(0, rng.Next(1, 16)).Select(_ => (byte)rng.Next(256)));
                    break;
                case 3 when data.Count > 4: // duplicate a chunk
                {
                    var start = rng.Next(data.Count);
                    var len = Math.Min(rng.Next(1, 64), data.Count - start);
                    data.InsertRange(rng.Next(data.Count), data.GetRange(start, len));
                    break;
                }

                case 4: // insert a hostile JSON token
                    data.InsertRange(rng.Next(data.Count + 1), Encoding.UTF8.GetBytes(JsonTokens[rng.Next(JsonTokens.Length)]));
                    break;
                case 5 when data.Count > 0: // replace a JSON value after a ':'
                {
                    var colon = data.IndexOf((byte)':', rng.Next(data.Count));
                    if (colon >= 0)
                    {
                        data.InsertRange(colon + 1, Encoding.UTF8.GetBytes(JsonTokens[rng.Next(JsonTokens.Length)] + ","));
                    }

                    break;
                }

                default: // swap two bytes
                    if (data.Count > 1)
                    {
                        int a = rng.Next(data.Count), b = rng.Next(data.Count);
                        (data[a], data[b]) = (data[b], data[a]);
                    }

                    break;
            }
        }

        return [.. data];
    }

    /// <summary>How many consecutive random seeds each target runs (MODIT_FUZZ_SEEDS; default 1). Use a large value locally to hunt.</summary>
    private static readonly int SeedCount = int.TryParse(Environment.GetEnvironmentVariable("MODIT_FUZZ_SEEDS"), out var s) && s > 0 ? s : 1;

    /// <summary>
    /// The first random seed for a fuzz target: a fixed FNV-1a hash of the name's UTF-8 bytes, so every run tries the
    /// same inputs (string.GetHashCode is randomized per process). MODIT_FUZZ_SEED overrides it to reproduce a failure.
    /// </summary>
    private static int FirstSeed(string name)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("MODIT_FUZZ_SEED"), out var overridden))
        {
            return overridden;
        }

        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(name))
        {
            hash = (hash ^ b) * 16777619u;
        }

        return unchecked((int)hash);
    }

    /// <summary>Runs a target over mutated seeds; only the allowed exception types may escape.</summary>
    private static void Fuzz(string name, byte[][] seeds, Action<byte[]> target, params Type[] allowed)
    {
        foreach (var seed in seeds)
        {
            target(seed); // seeds themselves must be accepted
        }

        // Distinct failures (exception type + throwing frame), so a long hunt reports every bug, not just the first.
        var failures = new Dictionary<string, string>();
        var first = FirstSeed(name);
        for (var k = 0; k < SeedCount; k++)
        {
            var rngSeed = unchecked(first + k);
            var rng = new Random(rngSeed);
            for (var i = 0; i < Iterations; i++)
            {
                var input = Mutate(rng, seeds[rng.Next(seeds.Length)]);
                var sw = Stopwatch.StartNew();
                try
                {
                    target(input);
                }
                catch (Exception ex) when (allowed.Any(t => t.IsInstanceOfType(ex)))
                {
                }
                catch (Exception ex)
                {
                    var site = ex.GetType().Name + " at " + ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
                    failures.TryAdd(site, $"{name}: seed {rngSeed} (MODIT_FUZZ_SEED={rngSeed}), iteration {i} threw {ex.GetType().Name}: {ex.Message}\n" +
                                          $"input (base64): {Convert.ToBase64String(input)}\n{ex.StackTrace}");
                }

                if (sw.Elapsed >= TimeSpan.FromSeconds(5))
                {
                    failures.TryAdd("slow", $"{name}: seed {rngSeed}, iteration {i} took {sw.Elapsed}\ninput (base64): {Convert.ToBase64String(input)}");
                }
            }

            if (failures.Count > 0 && SeedCount == 1)
            {
                break;
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n\n", failures.Values));
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    // ------------------------------------------------------------------ targets

    [Fact]
    public void MessageFraming() => Fuzz(nameof(MessageFraming),
        [Utf8("Content-Length: 2\r\n\r\n{}"), Utf8("Content-Length: 13\r\nContent-Type: x\r\n\r\n{\"a\":[1,2,3]}")],
        input =>
        {
            using var stream = new MemoryStream(input);
            while (Plugins.Protocol.MessageFraming.ReadAsync(stream, CancellationToken.None).GetAwaiter().GetResult() is not null)
            {
            }
        },
        typeof(ProtocolException), typeof(EndOfStreamException), typeof(ConnectionLostException), typeof(IOException));

    [Fact]
    public void PluginManifest_AndValidator()
    {
        var seed = Utf8("""
            {"id":"sample.hellogame","kind":"game","name":"Hello","version":"1.0.0","publisher":{"id":"p","name":"P"},"license":"MIT",
             "api":{"version":"^1.0"},"entry":{"runtime":"dotnet","path":"Hello.dll"},
             "permissions":[{"name":"net.http","scope":["api.example.com"],"reason":"r"},{"name":"fs.archive.read"}],"platforms":["windows-x64"]}
            """);
        Fuzz(nameof(PluginManifest_AndValidator), [seed], input =>
        {
            var manifest = PluginManifest.Parse(Encoding.UTF8.GetString(input));
            _ = ManifestValidator.Validate(manifest);
        }, typeof(ManifestException));
    }

    private static readonly JsonSerializerOptions Rpc = JsonRpcConnection.JsonOptions;

    /// <summary>Plugin → host responses, read the way the host reads them (strict: no nulls where the contract has none).</summary>
    [Fact]
    public void PluginResponses_AreReadStrictly()
    {
        var seeds = new (Type Type, byte[] Json)[]
        {
            (typeof(GameDescribeResult), JsonSerializer.SerializeToUtf8Bytes(new GameDescribeResult([new GameTypeInfo
            {
                GameType = "g", DisplayName = "G", Roots = new Dictionary<string, string> { ["game"] = "" }, RequiredFiles = ["a.exe"],
                Settings = [new GameSettingDto("loader", "Loader", ["a", "b"], "a")],
            }]), Rpc)),
            (typeof(PlanInstallResult), JsonSerializer.SerializeToUtf8Bytes(new PlanInstallResult { Rules = [new MappingRuleDto("", "game", "")], Notes = ["n"], KeepArchive = new WholeArchiveDto("game", "mods/a.jar") }, Rpc)),
            (typeof(GenerateFilesResult), JsonSerializer.SerializeToUtf8Bytes(new GenerateFilesResult { Files = [new GeneratedFileDto("local", "Plugins.txt", "*A.esp")], Diagnostics = [new DiagnosticDto("warning", "X", "m")], Order = ["A.esp"] }, Rpc)),
            (typeof(SourceSearchResult), JsonSerializer.SerializeToUtf8Bytes(new SourceSearchResult([new SourcePackageDto { PackageId = "a", Name = "A", Owner = "o", LatestVersion = "1", Categories = ["c"] }]), Rpc)),
            (typeof(SourceReleaseDto), JsonSerializer.SerializeToUtf8Bytes(new SourceReleaseDto("a", "1", [new DependencyDto("b", "")], 10), Rpc)),
            (typeof(DownloadTicket), JsonSerializer.SerializeToUtf8Bytes(new DownloadTicket("https://x.test/a.zip", "a.zip", 10) { Sha512 = new string('a', 128) }, Rpc)),
            (typeof(SourceReadProfileResult), JsonSerializer.SerializeToUtf8Bytes(new SourceReadProfileResult("p", [new ForeignModDto("a", "1", true)], "f") { Notes = ["n"] }, Rpc)),
            (typeof(SourceDescribeResult), JsonSerializer.SerializeToUtf8Bytes(new SourceDescribeResult("S", [new SourceGameDto("k", null)]) { ProfileImport = new ProfileImportDto("l", ["*.x"]) }, Rpc)),
        };

        var read = typeof(ProtocolJson).GetMethod(nameof(ProtocolJson.Read))!;
        foreach (var (type, json) in seeds)
        {
            var generic = read.MakeGenericMethod(type);
            Fuzz("response-" + type.Name, [json], input =>
            {
                try
                {
                    generic.Invoke(null, [JsonNode.Parse(input), null]);
                }
                catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    throw ex.InnerException;
                }
            }, typeof(JsonException));
        }

        // The specific attack: nulls where the host expects values.
        Assert.Throws<JsonException>(() => ProtocolJson.Read<GameDescribeResult>(JsonNode.Parse("""{"games":[null]}""")));
        Assert.Throws<JsonException>(() => ProtocolJson.Read<GameDescribeResult>(JsonNode.Parse("""{"games":[{"gameType":"g","displayName":"G","roots":null}]}""")));
        Assert.Throws<JsonException>(() => ProtocolJson.Read<PlanInstallResult>(JsonNode.Parse("""{"rules":[],"notes":[null]}""")));
        Assert.Throws<JsonException>(() => ProtocolJson.Read<GameDescribeResult>(JsonNode.Parse("""{"games":[{"gameType":"g","displayName":"G","roots":{"game":null}}]}""")));
    }

    [Fact]
    public void ModlistFiles()
    {
        var json = Utf8($$$"""
            {"format":"mwlist","formatVersion":"0.1","id":"3f2b6e1a-0c9d-4f7e-9b1a-2d3c4e5f6a7b","name":"L","revision":1,
             "createdAt":"2026-11-28T12:00:00+00:00","game":{"id":"modit.game.repo:repo","displayName":"R"},
             "mods":[{"key":"A-B","name":"A-B","version":"1.0.0","priority":0,"enabled":true,
               "files":[{"fileName":"A-B.zip","size":10,"hashes":{"sha256":"{{{new string('a', 64)}}}"},"sources":[{"source":"s","package":"A-B","version":"1.0.0"}]}]}],
             "order":{"assetPriority":["A-B"]}}
            """);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var s = zip.CreateEntry("modlist.json").Open();
            s.Write(json);
        }

        Fuzz(nameof(ModlistFiles), [json, ms.ToArray()], input => ModlistFile.Parse(input), typeof(ModlistFormatException));
    }

    /// <summary>Inputs the fuzzer found that once crashed the modlist reader; each must now be a ModlistFormatException.</summary>
    [Theory]
    [InlineData( // ModlistFiles seed -1396505368, iteration 1119: duplicate "version" in a source reference → ArgumentException in Validate
        "eyJmb3JtYXQiOiJtd2xpc3QiLCJmb3JtYXRWZXJzaW9uIjoiMC4xIiwiaWQiOiIzZjJiNmUxYS0wYzlkLTRmN2UtOWIxYS0yZDNjNGU1ZjZhN2IiLCJuYW1lIjoiTCIsInJldmlzaW9uIjoxLAogImNyZWF0ZWRBdCI6IjIwMjYtMTEtMjhUMTI6MDA6MDArMDA6MDAiLCJnYW1lIjp7ImlkIjoibW9kaXQuZ2FtZS5yZXBvOnJlcG8iLCJkaXNwbGF5TmFtZSI6IlIifSwKICJtb2RzIjpbeyJrZXkiOiJBLUIiLCJuYW1lIjoiQS1CIiwidmVyc2lvbiI6IjEuMC4wIiwicHJpb3JpdHkiOjAsImVuYWJsZWQiOnRydWUsCiAgICJmaWxlcyI6W3siZmlsZU5hbWUiOiJBLUIuemlwIiwic2l6ZSI6MTAsImhhc2hlcyI6eyJzaGEyNTYiOiJhYWFhYWFhN2FhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhIn0sInNvdXJjZXMiOlt7InNvdXJjZSI6InMiLCJwYWNrYWdlIjoiQS1CIiwidmVyc2lvbiI6IjEuMEEtQiIsInZlcnNpb24iOiIxLjAifV19XX1dLAogIm9yZGVyIjp7ImFzc2V0UHJpb3JpdHkiOlsiQS1CIl19fQ==")]
    public void ModlistFiles_Regressions(string base64) =>
        Assert.Throws<ModlistFormatException>(() => ModlistFile.Parse(Convert.FromBase64String(base64)));

    /// <summary>Duplicate property names are a format error anywhere in the document, including free-form extensions.</summary>
    [Fact]
    public void ModlistFiles_RejectDuplicateProperties() =>
        Assert.Throws<ModlistFormatException>(() => ModlistFile.Parse(Utf8("""
            {"format":"mwlist","formatVersion":"0.1","id":"3f2b6e1a-0c9d-4f7e-9b1a-2d3c4e5f6a7b","name":"L","game":{"id":"a:b"},
             "extensions":{"x":1,"x":2}}
            """)));

    [Fact]
    public void ArchivePaths()
    {
        Fuzz(nameof(ArchivePaths), [Utf8("BepInEx/plugins/Mod.dll"), Utf8("Data/textures/a b/c.dds"), Utf8("x.txt")], input =>
        {
            var normalized = ArchivePathValidator.Normalize(Encoding.UTF8.GetString(input));
            Assert.False(Path.IsPathRooted(normalized));
            Assert.DoesNotContain("..", normalized.Split('/'));
        }, typeof(UnsafeArchiveException));
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(Utf8(content));
            }
        }

        return ms.ToArray();
    }

    /// <summary>Corrupt archives must be rejected cleanly and never write outside the destination.</summary>
    [Fact]
    public void ArchiveExtraction()
    {
        var seeds = new[] { Zip(("a/b.txt", "hello"), ("c.dll", new string('x', 300))), Zip(("BepInEx/plugins/M.dll", "m"), ("manifest.json", "{}")) };
        var i = 0;
        Fuzz(nameof(ArchiveExtraction), seeds, input =>
        {
            var work = Path.Combine(_root, "extract", (i++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(work);
            var archive = Path.Combine(work, "in.zip");
            File.WriteAllBytes(archive, input);
            var dest = Path.Combine(work, "out");
            try
            {
                SafeArchiveExtractor.Extract(archive, dest, new ExtractionLimits { MaxTotalBytes = 10 * 1024 * 1024, MaxEntries = 1000 });
            }
            finally
            {
                var outside = Directory.EnumerateFileSystemEntries(work).Where(e => e != archive && e != dest).ToList();
                Assert.Empty(outside);
                Directory.Delete(work, recursive: true);
            }
        }, typeof(UnsafeArchiveException));
    }

    /// <summary>Plugin packages: extraction refuses unsafe paths; verification reports, never throws.</summary>
    [Fact]
    public void PluginPackages()
    {
        var plugin = Path.Combine(_root, "plugin");
        Directory.CreateDirectory(plugin);
        File.WriteAllText(Path.Combine(plugin, "plugin.json"), """
            {"id":"sample.fuzz","kind":"game","name":"Fuzz","version":"1.0.0","publisher":{"id":"p","name":"P"},"license":"MIT",
             "api":{"version":"^1.0"},"entry":{"runtime":"dotnet","path":"Fuzz.dll"},"permissions":[],"platforms":["windows-x64"]}
            """);
        File.WriteAllText(Path.Combine(plugin, "Fuzz.dll"), "binary");
        var packed = Path.Combine(_root, "seed.mitplugin");
        Packaging.Pack(plugin, packed, SigningKey.Generate());
        var i = 0;
        Fuzz(nameof(PluginPackages), [File.ReadAllBytes(packed)], input =>
        {
            var work = Path.Combine(_root, "pkg", (i++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(work);
            var file = Path.Combine(work, "p.mitplugin");
            File.WriteAllBytes(file, input);
            var dest = Path.Combine(work, "out");
            try
            {
                Packaging.ExtractSafely(file, dest);
                var v = Packaging.Verify(dest);
                Assert.True(v.Ok || v.Problems.Count > 0);
            }
            finally
            {
                Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(work), e => e != file && e != dest);
                Directory.Delete(work, recursive: true);
            }
        }, typeof(InvalidDataException), typeof(IOException));
    }

    [Fact]
    public void RegistryIndex_Parse()
    {
        var seed = new RegistryIndex
        {
            GeneratedAt = DateTimeOffset.UtcNow, Expires = DateTimeOffset.UtcNow.AddDays(1),
            Publishers = [new RegistryPublisher("p", "P", ["AAAA"])],
            Plugins = [new RegistryPlugin("a", "A", "game", "1.0.0", "p", "https://x.test/a", new string('a', 64), 10)],
            Revoked = new RegistryRevocations { Plugins = [new RevokedPlugin("b", ["*"], "r")], PublisherKeys = ["k"] },
        }.ToBytes();
        Fuzz(nameof(RegistryIndex_Parse), [seed], input =>
        {
            var index = RegistryIndex.Parse(input);
            ProtocolJson.EnsureNoNulls(index);
        }, typeof(JsonException));
    }

    // ------------------------------------------------------------------ plugin-side parsers of game/source files

    [Fact]
    public void SkyrimPluginHeaders()
    {
        static byte[] Plugin(uint flags, params string[] masters)
        {
            using var body = new MemoryStream();
            void Sub(string type, byte[] data)
            {
                body.Write(Encoding.ASCII.GetBytes(type));
                body.Write(BitConverter.GetBytes((ushort)data.Length));
                body.Write(data);
            }

            Sub("HEDR", new byte[12]);
            foreach (var m in masters)
            {
                Sub("MAST", Encoding.ASCII.GetBytes(m + "\0"));
                Sub("DATA", new byte[8]);
            }

            using var file = new MemoryStream();
            file.Write("TES4"u8);
            file.Write(BitConverter.GetBytes((uint)body.Length));
            file.Write(BitConverter.GetBytes(flags));
            file.Write(new byte[12]);
            body.Position = 0;
            body.CopyTo(file);
            return file.ToArray();
        }

        // The plugin calls Parse only after DataSize accepted the 24-byte header, with at most DataSize bytes of body.
        Fuzz(nameof(SkyrimPluginHeaders), [Plugin(0x1), Plugin(0x200, "Skyrim.esm", "Update.esm")], input =>
        {
            if (input.Length < PluginHeader.HeaderSize || PluginHeader.DataSize(input.AsSpan(0, PluginHeader.HeaderSize)) is not uint size)
            {
                return;
            }

            var body = input.AsSpan(PluginHeader.HeaderSize);
            _ = PluginHeader.Parse(input.AsSpan(0, PluginHeader.HeaderSize), body[..(int)Math.Min(size, (uint)body.Length)]);
        });
    }

    [Fact]
    public void MinecraftModMetadata()
    {
        Fuzz("fabric.mod.json", [Utf8("""{"schemaVersion":1,"id":"sodium","version":"0.6.0","name":"Sodium","depends":{"minecraft":">=1.21"}}""")],
            input => MinecraftGame.ParseFabric(Encoding.UTF8.GetString(input)), typeof(JsonException));
        Fuzz("quilt.mod.json", [Utf8("""{"quilt_loader":{"id":"q","version":"1","metadata":{"name":"Q"}}}""")],
            input => MinecraftGame.ParseQuilt(Encoding.UTF8.GetString(input)), typeof(JsonException));
        Fuzz("mods.toml", [Utf8("modLoader=\"javafml\"\n[[mods]]\nmodId=\"create\"\nversion=\"6.0\"\ndisplayName=\"Create\"\n[[dependencies.create]]\nmodId=\"neoforge\"\n")],
            input => MinecraftGame.ParseModsToml(Encoding.UTF8.GetString(input), "neoforge"));
    }

    [Fact]
    public void ModrinthModpackIndex() => Fuzz(nameof(ModrinthModpackIndex),
        [Utf8("""
            {"formatVersion":1,"game":"minecraft","versionId":"1","name":"P",
             "files":[{"path":"mods/a.jar","hashes":{},"env":{"client":"required"},"downloads":["https://cdn.modrinth.com/data/AANobbMI/versions/SODFAB01/a.jar"],"fileSize":1}],
             "dependencies":{"minecraft":"1.21.1"}}
            """)],
        input => ModrinthSource.ParseIndex(Encoding.UTF8.GetString(input), hasOverrides: true),
        typeof(JsonException), typeof(RpcErrorException));

    [Fact]
    public void CurseForgeManifests() => Fuzz(nameof(CurseForgeManifests),
        [Utf8("""
            {"minecraft":{"version":"1.20.1","modLoaders":[{"id":"forge-47.2.0","primary":true}]},
             "manifestType":"minecraftModpack","manifestVersion":1,"name":"Pack","version":"1","author":"a",
             "files":[{"projectID":238222,"fileID":4712868,"required":true}],"overrides":"overrides"}
            """)],
        input => CurseForgePack.ParseManifest(Encoding.UTF8.GetString(input)),
        typeof(RpcErrorException));

    [Fact]
    public void CurseForgeModLists() => Fuzz(nameof(CurseForgeModLists),
        [Utf8("<ul>\n<li><a href=\"https://www.curseforge.com/minecraft/mc-mods/jei\">Just Enough Items (JEI) (by mezz)</a></li>\n" +
              "<li><a href=\"https://www.curseforge.com/minecraft/texture-packs/faithful\">Faithful (by x)</a></li>\n</ul>")],
        input => CurseForgePack.ParseModList(Encoding.UTF8.GetString(input)));

    [Fact]
    public void R2modmanProfiles() => Fuzz(nameof(R2modmanProfiles),
        [Utf8("- manifestVersion: 1\n  name: BepInEx-BepInExPack\n  enabled: true\n  versionNumber:\n    major: 5\n    minor: 4\n    patch: 2305\n"),
         Utf8("profileName: Friday\nmods:\n  - name: Zehs-REPOLib\n    version:\n      major: 4\n      minor: 3\n      patch: 0\n    enabled: true\n")],
        input => ForeignProfiles.Parse(Encoding.UTF8.GetString(input), "r2modman profile"),
        typeof(RpcErrorException));
}

using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using ModIt.Modlists;

namespace ModIt.Modlists.Tests;

public sealed class FormatTests
{
    private static readonly string Sha = new('a', 64);

    private static ModlistMod Mod(string key, string version = "1.0.0", int priority = 0, bool enabled = true, string? sha = null) => new()
    {
        Key = key,
        Name = key,
        Version = version,
        Priority = priority,
        Enabled = enabled,
        Files =
        [
            new ModlistFileEntry
            {
                FileName = key + ".zip",
                Size = 10,
                Hashes = new ModlistHashes { Sha256 = sha ?? Sha },
                Sources = [new JsonObject { ["source"] = "modit.source.thunderstore", ["package"] = key, ["version"] = version }],
            },
        ],
    };

    private static Modlist List(params ModlistMod[] mods) => new()
    {
        Id = "3f2b6e1a-0c9d-4f7e-9b1a-2d3c4e5f6a7b",
        Name = "Test list",
        Game = new ModlistGame { Id = "modit.game.repo:repo", DisplayName = "R.E.P.O." },
        CreatedAt = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero),
        Mods = mods,
        Order = new ModlistOrder { AssetPriority = mods.OrderBy(m => m.Priority).Select(m => m.Key).ToList() },
    };

    [Fact]
    public void MissingSha256_IsAllowedOnlyForALatestFileWithASourcePackage()
    {
        static ModlistFileEntry NoHash(bool withPackage) => new()
        {
            FileName = "m.zip",
            Size = 0,
            Sources = [withPackage ? new JsonObject { ["source"] = "s", ["package"] = "m" } : new JsonObject { ["source"] = "s" }],
        };

        var starter = Mod("m") with { Version = "latest", VersionPolicy = "latest", Files = [NoHash(true)] };
        Assert.Empty(ModlistFile.Validate(List(starter)));
        Assert.Empty(ModlistFile.Validate(List(starter with { VersionPolicy = null }) with { Mode = "flexible" }));

        Assert.Contains(ModlistFile.Validate(List(starter with { VersionPolicy = "exact" })), p => p.Contains("sha256 is missing", StringComparison.Ordinal));
        Assert.Contains(ModlistFile.Validate(List(starter with { VersionPolicy = null })), p => p.Contains("sha256 is missing", StringComparison.Ordinal)); // list mode is exact
        Assert.Contains(ModlistFile.Validate(List(starter with { Files = [NoHash(false)] })), p => p.Contains("sha256 is missing", StringComparison.Ordinal));
        Assert.Contains(ModlistFile.Validate(List(Mod("m", sha: "xyz"))), p => p.Contains("64 hex", StringComparison.Ordinal));
    }

    [Fact]
    public void RoundTrip_PreservesContent_AndHashIsStable()
    {
        var list = List(Mod("BepInEx-BepInExPack", "5.4.2305", 0), Mod("Zehs-REPOLib", "4.3.0", 1)) with
        {
            Extensions = new JsonObject { ["some.plugin"] = new JsonObject { ["x"] = 1 } },
        };
        var back = ModlistFile.Parse(ModlistFile.ToBytes(list));

        Assert.Equal(ModlistFile.Hash(list), ModlistFile.Hash(back));
        Assert.Equal(2, back.Mods.Count);
        Assert.Equal("modit.source.thunderstore", back.Mods[0].Files[0].Sources[0]["source"]!.GetValue<string>());
        Assert.Equal(1, back.Extensions!["some.plugin"]!["x"]!.GetValue<int>());
        Assert.StartsWith("sha256:", ModlistFile.Hash(list), StringComparison.Ordinal);
        Assert.NotEqual(ModlistFile.Hash(list), ModlistFile.Hash(list with { Name = "Other" }));
    }

    [Fact]
    public void ZipContainer_IsRead()
    {
        var json = ModlistFile.ToBytes(List(Mod("A-B")));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var s = zip.CreateEntry("modlist.json").Open();
            s.Write(json);
        }

        Assert.Equal("A-B", ModlistFile.Parse(ms.ToArray()).Mods[0].Key);
    }

    public static TheoryData<string, Func<Modlist, Modlist>> Invalid => new()
    {
        { "sha256", l => l with { Mods = [Mod("A-B", sha: "nothex")] } },
        { "duplicate key", l => l with { Mods = [Mod("A-B"), Mod("a-b")] } },
        { "key may only", l => l with { Mods = [Mod("../evil")] } },
        { "game id", l => l with { Game = new ModlistGame { Id = "no colon here" } } },
        { "mode", l => l with { Mode = "yolo" } },
        { "UUID", l => l with { Id = "not-a-uuid" } },
        { "format version", l => l with { FormatVersion = "9.0" } },
        { "plain file name", l => l with { Mods = [Mod("A-B") with { Files = [Mod("A-B").Files[0] with { FileName = @"..\..\evil.zip" }] }] } },
        { "isn't in the list", l => l with { Mods = [Mod("A-B") with { Dependencies = [new ModlistDependency("C-D")] }] } },
        { "'source' name", l => l with { Mods = [Mod("A-B") with { Files = [Mod("A-B").Files[0] with { Sources = [new JsonObject { ["url"] = "https://x" }] }] }] } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_ListsAreRejected(string expected, Func<Modlist, Modlist> corrupt)
    {
        var bytes = ModlistFile.ToBytes(corrupt(List(Mod("A-B"))) with { Order = null });
        var ex = Assert.Throws<ModlistFormatException>(() => ModlistFile.Parse(bytes));
        Assert.Contains(expected, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("[1,2,3]")]
    [InlineData("PKnot-a-zip")]
    public void Garbage_IsRejectedCleanly(string content) =>
        Assert.Throws<ModlistFormatException>(() => ModlistFile.Parse(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public void Diff_ReportsAddRemoveVersionEnabledAndOrder()
    {
        var a = List(Mod("A-A", "1.0", 0), Mod("B-B", "1.0", 1), Mod("C-C", "1.0", 2, enabled: true));
        var b = List(Mod("B-B", "2.0", 0), Mod("A-A", "1.0", 1), Mod("C-C", "1.0", 2, enabled: false), Mod("D-D", "1.0", 3));
        var diff = ModlistDiffer.Diff(a, b);

        Assert.Contains(diff.Changes, c => c is { Key: "D-D", Change: ModChange.Added });
        Assert.Contains(diff.Changes, c => c is { Key: "B-B", Change: ModChange.VersionChanged, OldVersion: "1.0", NewVersion: "2.0" });
        Assert.Contains(diff.Changes, c => c is { Key: "C-C", Change: ModChange.EnabledChanged });
        Assert.True(diff.OrderChanged);
        Assert.True(ModlistDiffer.Diff(a, a).Identical);
        Assert.Contains(ModlistDiffer.Diff(b, a).Changes, c => c is { Key: "D-D", Change: ModChange.Removed });
    }

    [Fact]
    public void WriteRefusesInvalidLists()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mwlist");
        Assert.Throws<ModlistFormatException>(() => ModlistFile.Write(List(Mod("A-B", sha: "x")), path));
        Assert.False(File.Exists(path));
    }
}

using System.Formats.Tar;
using System.IO.Compression;
using ModIt.Archives;

namespace ModIt.Archives.Tests;

public sealed class ArchiveSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "archives-" + Guid.NewGuid().ToString("N"));

    public ArchiveSafetyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("readme.txt", "readme.txt")]
    [InlineData("Data/textures/a.dds", "Data/textures/a.dds")]
    [InlineData(@"Data\meshes\b.nif", "Data/meshes/b.nif")]
    [InlineData("folder/", "folder")]
    public void Normalize_AcceptsPlainRelativePaths(string input, string expected) =>
        Assert.Equal(expected, ArchivePathValidator.Normalize(input));

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("a/./b.txt")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\Windows\evil.dll")]
    [InlineData("C:/Windows/evil.dll")]
    [InlineData("c:evil.dll")]
    [InlineData("file.txt:hidden")]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("dir/AUX.dll")]
    [InlineData("LPT1")]
    [InlineData("name.")]
    [InlineData("name ")]
    [InlineData("a//b")]
    [InlineData("we<ird")]
    [InlineData("tab\there")]
    [InlineData("")]
    public void Normalize_RejectsUnsafePaths(string input) =>
        Assert.Throws<UnsafeArchiveException>(() => ArchivePathValidator.Normalize(input));

    [Fact]
    public void Extract_NormalZip_WritesAllFiles()
    {
        var zip = MakeZip(("Mod/a.txt", "a"u8.ToArray()), ("Mod/sub/b.txt", "bb"u8.ToArray()));
        var dest = Path.Combine(_root, "out");

        var result = SafeArchiveExtractor.Extract(zip, dest);

        Assert.Equal(2, result.Files.Count);
        Assert.Equal("bb", File.ReadAllText(Path.Combine(dest, "Mod", "sub", "b.txt")));
        Assert.Equal(3, result.TotalBytes);
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("ok/../../escape.txt")]
    [InlineData("C:/escape.txt")]
    [InlineData("/escape.txt")]
    [InlineData("file.txt:ads")]
    [InlineData("NUL.txt")]
    public void Extract_MaliciousEntry_WritesNothingAnywhere(string evilName)
    {
        var zip = MakeZip(("good.txt", "fine"u8.ToArray()), (evilName, "evil"u8.ToArray()));
        var dest = Path.Combine(_root, "nested", "out");
        var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length;

        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(zip, dest));

        // Validation happens before any write: not even the good entry was extracted.
        Assert.Equal(before, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length);
        Assert.False(File.Exists(Path.Combine(_root, "nested", "escape.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
    }

    [Fact]
    public void Extract_CaseInsensitiveDuplicates_Rejected()
    {
        var zip = MakeZip(("Readme.txt", "1"u8.ToArray()), ("README.TXT", "2"u8.ToArray()));
        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(zip, Path.Combine(_root, "out")));
    }

    [Fact]
    public void Extract_FileUsedAsFolder_Rejected()
    {
        var zip = MakeZip(("a", "1"u8.ToArray()), ("a/b.txt", "2"u8.ToArray()));
        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(zip, Path.Combine(_root, "out")));
    }

    [Fact]
    public void Extract_TarWithSymlink_Rejected()
    {
        var tarPath = Path.Combine(_root, "links.tar");
        using (var stream = File.Create(tarPath))
        using (var writer = new TarWriter(stream, TarEntryFormat.Pax))
        {
            var file = new PaxTarEntry(TarEntryType.RegularFile, "real.txt") { DataStream = new MemoryStream("x"u8.ToArray()) };
            writer.WriteEntry(file);
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link.txt") { LinkName = "../../../Windows/System32" });
        }

        var dest = Path.Combine(_root, "out");
        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(tarPath, dest));
        Assert.Empty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Extract_HighCompressionRatio_RejectedAsBomb()
    {
        var zeros = new byte[8 * 1024 * 1024];
        var zip = MakeZip(("bomb.bin", zeros));
        var limits = new ExtractionLimits { MaxCompressionRatio = 50, RatioCheckMinBytes = 1024 * 1024 };

        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(zip, Path.Combine(_root, "out"), limits));
    }

    [Fact]
    public void Extract_TotalSizeLimit_EnforcedWhileWriting()
    {
        var zip = MakeZip(("a.bin", new byte[300_000]), ("b.bin", new byte[300_000]));
        var limits = new ExtractionLimits { MaxTotalBytes = 400_000, MaxCompressionRatio = double.MaxValue };

        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(zip, Path.Combine(_root, "out"), limits));
    }

    [Fact]
    public void Extract_EntryCountLimit_Enforced()
    {
        var entries = Enumerable.Range(0, 20).Select(i => ($"f{i}.txt", "x"u8.ToArray())).ToArray();
        var zip = MakeZip(entries);

        Assert.Throws<UnsafeArchiveException>(() =>
            SafeArchiveExtractor.Extract(zip, Path.Combine(_root, "out"), new ExtractionLimits { MaxEntries = 10 }));
    }

    [Fact]
    public void Extract_NotAnArchive_ReportsCleanly()
    {
        var path = Path.Combine(_root, "fake.zip");
        File.WriteAllText(path, "this is not an archive");
        Assert.Throws<UnsafeArchiveException>(() => SafeArchiveExtractor.Extract(path, Path.Combine(_root, "out")));
    }

    [Fact]
    public void Extract_NonEmptyDestination_Refused()
    {
        var zip = MakeZip(("a.txt", "a"u8.ToArray()));
        var dest = Path.Combine(_root, "out");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "existing.txt"), "keep");

        Assert.Throws<InvalidOperationException>(() => SafeArchiveExtractor.Extract(zip, dest));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(dest, "existing.txt")));
    }

    private string MakeZip(params (string Name, byte[] Content)[] entries)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var s = entry.Open();
            s.Write(content);
        }

        return path;
    }
}

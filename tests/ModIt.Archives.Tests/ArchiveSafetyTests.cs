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


    /// <summary>
    /// Large mods (e.g. big unofficial patches) are packed with a dictionary over 64 MB, the archive library's own limit.
    /// The file's repeats reach back further than that, so it only comes out right with the whole dictionary.
    /// </summary>
    [Fact]
    public void Extract_A7zNeedingMoreThan64MbOfHistory_Works()
    {
        var content = new byte[66 * 1024 * 1024];
        new Random(7).NextBytes(content);
        var archive = Path.Combine(_root, "big-dictionary.7z");
        Write7zLzma2(archive, "Data/big.bin", content, dictionaryProperty: 30); // 128 MB
        var dest = Path.Combine(_root, "big");

        var result = SafeArchiveExtractor.Extract(archive, dest);

        Assert.Equal(content.Length, Assert.Single(result.Files).Size);
        Assert.True(content.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dest, "Data", "big.bin"))));
    }

    /// <summary>A minimal .7z holding one file as LZMA2 (stored chunks, which still fill the dictionary).</summary>
    private static void Write7zLzma2(string path, string name, byte[] content, byte dictionaryProperty)
    {
        var packed = new MemoryStream();
        for (var at = 0; at < content.Length; at += 65536)
        {
            var size = Math.Min(65536, content.Length - at);
            packed.WriteByte((byte)(at == 0 ? 1 : 2)); // a stored chunk; the first resets the dictionary
            packed.WriteByte((byte)((size - 1) >> 8));
            packed.WriteByte((byte)(size - 1));
            packed.Write(content, at, size);
        }

        packed.WriteByte(0);

        static byte[] Number(long value) => [0xFF, .. BitConverter.GetBytes(value)];
        var nameBytes = System.Text.Encoding.Unicode.GetBytes(name + "\0");
        byte[] header =
        [
            0x01, 0x04,
            0x06, 0x00, 0x01, 0x09, .. Number(packed.Length), 0x00, // one packed stream
            0x07, 0x0B, 0x01, 0x00, 0x01, 0x21, 0x21, 0x01, dictionaryProperty, // one folder: LZMA2
            0x0C, .. Number(content.Length), 0x0A, 0x01, .. BitConverter.GetBytes(Crc(content)), 0x00, 0x08, 0x00, 0x00,
            0x05, 0x01, 0x11, .. Number(nameBytes.Length + 1), 0x00, .. nameBytes, 0x00, 0x00, // one file
        ];
        byte[] start = [.. BitConverter.GetBytes(packed.Length), .. BitConverter.GetBytes((long)header.Length), .. BitConverter.GetBytes(Crc(header))];

        using var file = File.Create(path);
        file.Write([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04]);
        file.Write(BitConverter.GetBytes(Crc(start)));
        file.Write(start);
        packed.WriteTo(file);
        file.Write(header);
    }

    private static uint Crc(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
        }

        return ~crc;
    }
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

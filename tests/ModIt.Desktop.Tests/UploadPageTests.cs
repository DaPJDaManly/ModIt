using System.IO.Compression;
using System.Text;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Tests;

/// <summary>The Upload Files page's helpers: understanding what people paste, and filling the form from the mod file.</summary>
public sealed class UploadPageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "upload-" + Guid.NewGuid().ToString("N")[..10]);

    [Theory]
    [InlineData("alex/our-mods", "alex/our-mods")]
    [InlineData("https://github.com/alex/our-mods", "alex/our-mods")]
    [InlineData("https://github.com/alex/our-mods/releases/tag/patpack-v1.3.3", "alex/our-mods")]
    [InlineData("github.com/alex/our-mods.git", "alex/our-mods")]
    [InlineData("  alex/our-mods/  ", "alex/our-mods")]
    [InlineData("our-mods", null)]
    [InlineData("https://example.com/x", null)]
    [InlineData("alex/our mods", null)]
    public void PastedRepositories_AreUnderstood(string text, string? expected) =>
        Assert.Equal(expected, UploadViewModel.NormalizeRepository(text));

    [Fact]
    public void ModFile_FillsNameVersionAndRequirements()
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "Patpack-1.3.3.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var s = archive.CreateEntry("manifest.json").Open();
            s.Write(Encoding.UTF8.GetBytes("""{"name":"Patpack","version_number":"1.3.3","dependencies":["BepInEx-BepInExPack-5.4.2305","Zehs-REPOLib-4.5.1"]}"""));
        }

        var info = UploadViewModel.ReadModFile(zip);
        Assert.Equal(("Patpack", "1.3.3"), (info.Name, info.Version));
        Assert.Equal(["BepInEx-BepInExPack-5.4.2305", "Zehs-REPOLib-4.5.1"], info.Requires);

        var notAZip = Path.Combine(_root, "readme.txt");
        File.WriteAllText(notAZip, "hello");
        Assert.Equal(new ModFileInfo(null, null, []).Requires, UploadViewModel.ReadModFile(notAZip).Requires);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

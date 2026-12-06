using System.IO.Compression;
using System.Text;
using Microsoft.Win32;

namespace ModIt.Setup.Tests;

/// <summary>
/// ModIt Setup: which release it picks, what it accepts as a download, and installing, updating and removing in a
/// throwaway folder and registry key (never the real ones).
/// </summary>
public sealed class SetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "setup-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _keyRoot = @"Software\ModIt-Tests\" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyRoot, throwOnMissingSubKey: false);
        Installation.DeleteFolder(_root);
    }

    private Installation Layout() => new(
        Path.Combine(_root, "Programs", "ModIt"),
        Path.Combine(_root, "StartMenu"),
        Path.Combine(_root, "Desktop"),
        _keyRoot + @"\Uninstall\ModIt",
        _keyRoot + @"\Classes");

    private string Zip(string name, params (string Path, string Text)[] files)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in files)
        {
            using var s = zip.CreateEntry(entry).Open();
            s.Write(Encoding.UTF8.GetBytes(text));
        }

        return path;
    }

    private const string Url = "https://github.com/" + Releases.Repository + "/releases/download/";

    [Fact]
    public void NewestRelease_IsTheFirstPublishedOneWithTheAppZipAndItsChecksum()
    {
        var json = $$"""
            [
              { "tag_name": "v0.9.0-alpha", "draft": true, "assets": [
                  { "name": "ModIt-0.9.0-alpha-win-x64.zip", "browser_download_url": "{{Url}}v0.9.0-alpha/ModIt-0.9.0-alpha-win-x64.zip", "size": 9 },
                  { "name": "ModIt-0.9.0-alpha-win-x64.zip.sha256", "browser_download_url": "{{Url}}v0.9.0-alpha/ModIt-0.9.0-alpha-win-x64.zip.sha256" } ] },
              { "tag_name": "v0.8.2-alpha", "draft": false, "prerelease": true, "assets": [
                  { "name": "ModIt-0.8.2-alpha-win-x64.zip", "browser_download_url": "{{Url}}v0.8.2-alpha/ModIt-0.8.2-alpha-win-x64.zip", "size": 9 } ] },
              { "tag_name": "v0.8.1-alpha", "draft": false, "prerelease": true, "assets": [
                  { "name": "ModIt-0.8.1-alpha-win-x64.zip", "browser_download_url": "https://evil.example/ModIt-0.8.1-alpha-win-x64.zip", "size": 9 },
                  { "name": "ModIt-0.8.1-alpha-win-x64.zip.sha256", "browser_download_url": "{{Url}}v0.8.1-alpha/ModIt-0.8.1-alpha-win-x64.zip.sha256" } ] },
              { "tag_name": "v0.8.0-alpha", "draft": false, "prerelease": true, "assets": [
                  { "name": "ModIt-Setup.exe", "browser_download_url": "{{Url}}v0.8.0-alpha/ModIt-Setup.exe" },
                  { "name": "ModIt-0.8.0-alpha-win-x64.zip", "browser_download_url": "{{Url}}v0.8.0-alpha/ModIt-0.8.0-alpha-win-x64.zip", "size": 76000000 },
                  { "name": "ModIt-0.8.0-alpha-win-x64.zip.sha256", "browser_download_url": "{{Url}}v0.8.0-alpha/ModIt-0.8.0-alpha-win-x64.zip.sha256" } ] }
            ]
            """;
        // The draft, the one without a checksum, and the one hosted elsewhere are skipped; alpha releases count.
        var release = Releases.Newest(json)!;
        Assert.Equal("v0.8.0-alpha", release.Tag);
        Assert.Equal("ModIt-0.8.0-alpha-win-x64.zip", release.ZipName);
        Assert.Equal(76000000, release.ZipSize);
        Assert.Null(Releases.Newest("[]"));
        Assert.Null(Releases.Newest("""{"message":"Not Found"}"""));
    }

    [Fact]
    public void OnlyTheRepositorysOwnReleaseFiles_AndARealChecksum_AreAccepted()
    {
        Assert.True(Releases.IsReleaseUrl(Url + "v1/ModIt-1-win-x64.zip"));
        Assert.False(Releases.IsReleaseUrl("http://github.com/" + Releases.Repository + "/releases/download/v1/x.zip"));
        Assert.False(Releases.IsReleaseUrl("https://github.com/someone/else/releases/download/v1/x.zip"));
        Assert.False(Releases.IsReleaseUrl("https://github.com.evil.example/" + Releases.Repository + "/releases/download/v1/x.zip"));

        var hash = new string('A', 64);
        Assert.Equal(new string('a', 64), Releases.ExpectedHash($"{hash}  ModIt-1-win-x64.zip\n"));
        Assert.Equal(new string('a', 64), Releases.ExpectedHash(hash));
        Assert.Null(Releases.ExpectedHash("not a hash"));
    }

    [Fact]
    public void Install_Update_AndRemove_LeaveOnlyWhatTheyShould()
    {
        var install = Layout();
        Assert.False(install.IsInstalled);

        install.Replace(install.Unpack(Zip("v1.zip", ("ModIt.exe", "v1"), ("plugins/a/a.dll", "a"), ("old-only.txt", "x"))));
        var setup = Path.Combine(_root, "ModIt-Setup.exe");
        File.WriteAllText(setup, "setup");
        install.Register("1.0.0", install.KeepSetupCopy(setup));
        Assert.True(install.IsInstalled);
        Assert.Equal("1.0.0", install.InstalledVersion());
        using (var key = Registry.CurrentUser.OpenSubKey(install.UninstallKey)!)
        {
            Assert.Equal($"\"{Path.Combine(install.InstallDir, Installation.SetupCopyName)}\" --uninstall", key.GetValue("UninstallString"));
            Assert.Equal(install.ExePath, key.GetValue("DisplayIcon"));
        }

        // An update replaces the whole program folder: files the new release doesn't have are gone.
        install.Replace(install.Unpack(Zip("v2.zip", ("ModIt.exe", "v2"), ("plugins/a/a.dll", "a2"))));
        Assert.Equal("v2", File.ReadAllText(install.ExePath));
        Assert.False(File.Exists(Path.Combine(install.InstallDir, "old-only.txt")));
        Assert.False(Directory.Exists(install.InstallDir + ".old"));
        Assert.False(Directory.Exists(install.InstallDir + ".new"));

        // Link schemes registered to open this ModIt are removed; another program's are left alone.
        foreach (var (scheme, command) in new[] { ("nxm", $"\"{install.ExePath}\" --open-link \"%1\""), ("other", "\"C:\\Other\\other.exe\" \"%1\"") })
        {
            using var key = Registry.CurrentUser.CreateSubKey(install.ClassesKey + $@"\{scheme}\shell\open\command");
            key.SetValue(null, command);
        }

        Directory.CreateDirectory(install.StartMenuDir);
        File.WriteAllText(install.StartMenuShortcut, "lnk");
        install.Remove();
        Assert.False(Directory.Exists(install.InstallDir));
        Assert.False(File.Exists(install.StartMenuShortcut));
        Assert.Null(Registry.CurrentUser.OpenSubKey(install.UninstallKey));
        Assert.Null(Registry.CurrentUser.OpenSubKey(install.ClassesKey + @"\nxm"));
        Assert.NotNull(Registry.CurrentUser.OpenSubKey(install.ClassesKey + @"\other"));
    }

    [Fact]
    public void ADownloadWithoutModIt_OrLeavingItsFolder_IsRefused_AndTheInstalledCopyStays()
    {
        var install = Layout();
        install.Replace(install.Unpack(Zip("v1.zip", ("ModIt.exe", "v1"))));

        Assert.Throws<InvalidDataException>(() => install.Unpack(Zip("empty.zip", ("readme.txt", "no app here"))));
        Assert.Throws<IOException>(() => install.Unpack(Zip("evil.zip", ("ModIt.exe", "x"), ("../../escaped.txt", "x"))));
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
        Assert.Equal("v1", File.ReadAllText(install.ExePath));
    }
}

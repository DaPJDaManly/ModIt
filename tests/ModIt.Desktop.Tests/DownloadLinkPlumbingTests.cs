using System.Runtime.Versioning;
using Microsoft.Win32;
using ModIt.Desktop.Services;
using ModIt.Platform.Windows;

namespace ModIt.Desktop.Tests;

/// <summary>
/// Registering ModIt for a site's download links (in a throwaway registry key, never the real Classes key), and handing
/// a link to the ModIt already running.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DownloadLinkPlumbingTests : IDisposable
{
    private readonly string _testKey = @"Software\ModIt-tests\" + Guid.NewGuid().ToString("N")[..10];

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);

    [Fact]
    public void Registering_PointsTheSchemeAtThisModIt_AndOnlyItsOwnRegistrationIsRemoved()
    {
        var classes = new UrlSchemeRegistration(_testKey + @"\Classes");
        const string exe = @"C:\Apps\ModIt\ModIt.exe";
        Assert.Null(classes.CurrentCommand("nxm"));

        // Another program holds the scheme: it's named, and removing "ours" leaves it alone.
        using (var other = Registry.CurrentUser.CreateSubKey(_testKey + @"\Classes\nxm\shell\open\command"))
        {
            other.SetValue(null, "\"C:\\Program Files\\Black Tree Gaming Ltd\\Vortex\\Vortex.exe\" -d \"%1\"");
        }

        Assert.Equal("Vortex.exe", UrlSchemeRegistration.ProgramIn(classes.CurrentCommand("nxm")));
        Assert.False(classes.IsRegistered("nxm", exe, null));
        Assert.False(classes.Unregister("nxm", exe, null));
        Assert.NotNull(classes.CurrentCommand("nxm"));

        classes.Register("nxm", exe, @"D:\ModIt Data", "Nexus Mods download link (ModIt)");
        Assert.True(classes.IsRegistered("nxm", exe, @"D:\ModIt Data"));
        Assert.Equal("\"C:\\Apps\\ModIt\\ModIt.exe\" --home \"D:\\ModIt Data\" --open-link \"%1\"", classes.CurrentCommand("nxm"));
        using (var root = Registry.CurrentUser.OpenSubKey(_testKey + @"\Classes\nxm")!)
        {
            Assert.Equal("", root.GetValue("URL Protocol"));
        }

        Assert.True(classes.Unregister("nxm", exe, @"D:\ModIt Data"));
        Assert.Null(classes.CurrentCommand("nxm"));
        Assert.Throws<ArgumentException>(() => classes.Register("bad\\scheme", exe, null, "x"));
    }

    [Fact]
    public async Task ALink_IsHandedToTheRunningModIt_ForThisDataFolderOnly()
    {
        var home = Path.Combine(Path.GetTempPath(), "modit-tests", "pipe-" + Guid.NewGuid().ToString("N")[..10]);
        Assert.False(LinkPipe.TrySend(home, "nxm://x/mods/1/files/2", timeoutMs: 200)); // nothing running

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var pipe = new LinkPipe(home);
        pipe.Start(link => received.TrySetResult(link));
        await Task.Delay(100);

        Assert.False(LinkPipe.TrySend(home + "-other", "nxm://x", timeoutMs: 200)); // another data folder's ModIt isn't asked
        Assert.True(LinkPipe.TrySend(home, "nxm://skyrimspecialedition/mods/3479/files/200?key=k&expires=1"));
        Assert.Equal("nxm://skyrimspecialedition/mods/3479/files/200?key=k&expires=1", await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(LinkPipe.TrySend(home, new string('x', 3000))); // too long to be a link
    }

    [Fact]
    public async Task OnlyOnePlainLine_IsReadFromThePipe()
    {
        Assert.Equal("nxm://a", await LinkPipe.ReadLinkAsync(new MemoryStream("nxm://a\n"u8.ToArray()), CancellationToken.None));
        Assert.Null(await LinkPipe.ReadLinkAsync(new MemoryStream("nxm://a\u0007b"u8.ToArray()), CancellationToken.None));
        Assert.Null(await LinkPipe.ReadLinkAsync(new MemoryStream(new byte[5000]), CancellationToken.None));
        Assert.Null(await LinkPipe.ReadLinkAsync(new MemoryStream(), CancellationToken.None));
    }
}

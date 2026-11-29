using System.IO.Compression;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Third-party plugin packages (.mitplugin): signing, verification, tamper detection, install consent state,
/// publisher pinning; and the signed registry index: trust, rollback/expiry/signature checks, hash-checked
/// installs and revocation (which persists while offline). Uses the sample plugin from samples/.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PackageRegistryTests : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "pkg-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly SigningKey _publisher = SigningKey.Generate();
    private readonly SigningKey _registryRoot = SigningKey.Generate();
    private readonly FakeRegistry _web = new();
    private PluginManager? _manager;

    private static string SampleDir => Path.Combine(AppContext.BaseDirectory, "samples", "ModIt.Sample.HelloGame");

    private PluginManager Manager(bool fresh = false)
    {
        if (_manager is not null && !fresh)
        {
            return _manager;
        }

        _manager?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        var home = Path.Combine(_root, "home");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(home, "plugins"),
            DataRoot = Path.Combine(home, "plugin-data"),
            LogsRoot = Path.Combine(home, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
            HttpHandler = _web,
        });
        _manager.InstallBundledAndDiscover();
        return _manager;
    }

    private string Pack(SigningKey? key, string name = "hello.mitplugin", Action<string>? editFolder = null)
    {
        var folder = SampleDir;
        if (editFolder is not null)
        {
            folder = Path.Combine(_root, "edit-" + Guid.NewGuid().ToString("N")[..6]);
            CopyDir(SampleDir, folder);
            editFolder(folder);
        }

        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name);
        File.Delete(path);
        Packaging.Pack(folder, path, key);
        return path;
    }

    [Fact]
    public async Task SignedPackage_InstallsTurnedOff_RunsAfterTheUserEnablesIt_AndTamperingIsCaught()
    {
        var manager = Manager();
        var package = Pack(_publisher);

        var inspection = manager.InspectPackage(package);
        Assert.True(inspection.CanInstall, string.Join("; ", inspection.Problems));
        Assert.True(inspection.Signed);
        Assert.Equal(_publisher.KeyId, inspection.PublisherKeyId);
        Assert.Null(inspection.VerifiedPublisher); // no registry yet
        Assert.Equal("Sample Studio", inspection.PublisherName);
        Assert.False(inspection.IsUpdate);
        Assert.Null(manager.Get("sample.hellogame")); // inspecting installs nothing

        Assert.True(manager.InstallPackage(package).CanInstall);
        var info = manager.Get("sample.hellogame")!;
        Assert.False(info.Enabled);
        Assert.Empty(info.Problems);
        Assert.Equal("Signed by an unverified publisher", info.Trust);

        await manager.SetEnabledAsync("sample.hellogame", true);
        var games = new PluginGameIntegrations(manager);
        await games.RefreshAsync();
        Assert.Contains(games.GameTypes, t => t.PluginId == "sample.hellogame" && t.GameType == "hello");

        // A file changed after install (while ModIt wasn't running it): the plugin stops loading.
        await manager.SetEnabledAsync("sample.hellogame", false);
        var installed = Directory.GetDirectories(Path.Combine(_root, "home", "plugins", "sample.hellogame")).Single();
        File.AppendAllText(Path.Combine(installed, "ModIt.Sample.HelloGame.dll"), "x");
        manager.Discover();
        Assert.Contains(manager.Get("sample.hellogame")!.Problems, p => p.Contains("Integrity check failed", StringComparison.Ordinal));
        Assert.False(manager.IsUsable("sample.hellogame"));
    }

    [Fact]
    public void Tampered_Unsigned_ForeignKey_AndBundledShadowing_AreHandled()
    {
        var manager = Manager();

        // A file added to a signed package after signing.
        var tampered = Pack(_publisher, "tampered.mitplugin");
        using (var zip = ZipFile.Open(tampered, ZipArchiveMode.Update))
        {
            using var s = zip.CreateEntry("extra.dll").Open();
            s.Write("evil"u8);
        }

        Assert.Contains(manager.InspectPackage(tampered).Problems, p => p.Contains("extra.dll", StringComparison.Ordinal));

        // A signature that doesn't match package.json.
        var forged = Pack(_publisher, "forged.mitplugin");
        using (var zip = ZipFile.Open(forged, ZipArchiveMode.Update))
        {
            zip.GetEntry(Packaging.SignatureFile)!.Delete();
            using var s = zip.CreateEntry(Packaging.SignatureFile).Open();
            s.Write(System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(SigningKey.Generate().Sign([1, 2, 3]))));
        }

        Assert.Contains(manager.InspectPackage(forged).Problems, p => p.Contains("signature", StringComparison.OrdinalIgnoreCase));

        // Path traversal inside the zip.
        var traversal = Path.Combine(_root, "traversal.mitplugin");
        using (var zip = ZipFile.Open(traversal, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("../../evil.txt").Open();
            s.Write("x"u8);
        }

        Assert.Contains(manager.InspectPackage(traversal).Problems, p => p.Contains("unsafe", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(_root, "home", "evil.txt")));

        // Unsigned packages install, clearly labeled.
        Assert.True(manager.InstallPackage(Pack(null, "unsigned.mitplugin")).CanInstall);
        Assert.Equal("Unsigned", manager.Get("sample.hellogame")!.Trust);

        // Once signed by one publisher, an update signed by another is refused.
        Assert.True(manager.InstallPackage(Pack(_publisher, "v1.mitplugin")).CanInstall);
        var other = manager.InstallPackage(Pack(SigningKey.Generate(), "other.mitplugin"));
        Assert.Contains(other.Problems, p => p.Contains("different publisher", StringComparison.Ordinal));

        // A package can't replace a plugin that ships with ModIt.
        var shadow = Pack(_publisher, "shadow.mitplugin", dir => File.WriteAllText(Path.Combine(dir, "plugin.json"),
            File.ReadAllText(Path.Combine(dir, "plugin.json")).Replace("sample.hellogame", "modit.game.generic", StringComparison.Ordinal)));
        Assert.Contains(manager.InspectPackage(shadow).Problems, p => p.Contains("included with ModIt", StringComparison.Ordinal));
    }

    private RegistryIndex Index(DateTimeOffset generated, string packageSha, long size, RegistryRevocations? revoked = null, DateTimeOffset? expires = null) => new()
    {
        GeneratedAt = generated,
        Expires = expires ?? generated.AddDays(30),
        Publishers = [new RegistryPublisher("sample-studio", "Sample Studio", [_publisher.PublicKey])],
        Plugins = [new RegistryPlugin("sample.hellogame", "Hello Game (sample)", "game", "1.0.0", "sample-studio", "https://cdn.registry.test/sample.hellogame-1.0.0.mitplugin", packageSha, size)],
        Revoked = revoked ?? new(),
    };

    private void Publish(RegistryIndex index, SigningKey? signer = null)
    {
        var bytes = index.ToBytes();
        _web.Files["https://registry.test/v0/index.json"] = bytes;
        _web.Files["https://registry.test/v0/index.json.sig"] = System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String((signer ?? _registryRoot).Sign(bytes)));
    }

    private PluginRegistry Registry(PluginManager manager) =>
        new(manager, new RegistryOptions("https://registry.test/v0/index.json", [_registryRoot.PublicKey]));

    [Fact]
    public async Task Registry_VerifiesItsIndex_InstallsHashCheckedPackages_AndRevokes()
    {
        var manager = Manager();
        var package = File.ReadAllBytes(Pack(_publisher));
        var sha = Convert.ToHexStringLower(SHA256.HashData(package));
        _web.Files["https://cdn.registry.test/sample.hellogame-1.0.0.mitplugin"] = package;
        var now = DateTimeOffset.UtcNow;

        // Not configured → off.
        Assert.False(await new PluginRegistry(manager, RegistryOptions.None).RefreshAsync());

        // Signed by someone else → ignored.
        var registry = Registry(manager);
        Publish(Index(now, sha, package.Length), SigningKey.Generate());
        Assert.False(await registry.RefreshAsync());
        Assert.Contains("trusted key", registry.LastError, StringComparison.Ordinal);
        Assert.Null(registry.Current);

        // Expired → ignored.
        Publish(Index(now.AddDays(-60), sha, package.Length));
        Assert.False(await registry.RefreshAsync());
        Assert.Contains("expired", registry.LastError, StringComparison.Ordinal);

        // Valid.
        Publish(Index(now, sha, package.Length));
        Assert.True(await registry.RefreshAsync(), registry.LastError);
        var entry = Assert.Single(registry.Available());
        Assert.Equal("Sample Studio", entry.PublisherName);
        Assert.Null(entry.InstalledVersion);

        var installed = await registry.InstallAsync("sample.hellogame");
        Assert.True(installed.CanInstall, string.Join("; ", installed.Problems));
        Assert.Equal("Sample Studio", installed.VerifiedPublisher);
        Assert.Equal("Verified publisher: Sample Studio", manager.Get("sample.hellogame")!.Trust);
        Assert.False(manager.Get("sample.hellogame")!.Enabled);

        // An older index (rollback) is refused.
        Publish(Index(now.AddHours(-1), sha, package.Length));
        Assert.False(await registry.RefreshAsync());
        Assert.Contains("rollback", registry.LastError, StringComparison.Ordinal);

        // A package that doesn't match the index's SHA-256 is discarded.
        _web.Files["https://cdn.registry.test/sample.hellogame-1.0.0.mitplugin"] = [.. package, 0];
        Publish(Index(now.AddMinutes(1), sha, package.Length + 1));
        Assert.True(await registry.RefreshAsync());
        Assert.Contains("SHA-256", (await Assert.ThrowsAsync<ModItException>(() => registry.InstallAsync("sample.hellogame"))).Message, StringComparison.Ordinal);

        // Revocation: the plugin stops being usable, and stays revoked after a restart while offline.
        await manager.SetEnabledAsync("sample.hellogame", true);
        Assert.True(manager.IsUsable("sample.hellogame"));
        Publish(Index(now.AddMinutes(2), sha, package.Length, new RegistryRevocations { Plugins = [new RevokedPlugin("sample.hellogame", ["1.0.0"], "Found to upload save files.")] }));
        Assert.True(await registry.RefreshAsync());
        Assert.False(manager.IsUsable("sample.hellogame"));
        Assert.Equal("Found to upload save files.", manager.Get("sample.hellogame")!.Revoked);
        await Assert.ThrowsAsync<PluginUnavailableException>(() => manager.RequestAsync("sample.hellogame", Methods.GameDescribe, null));
        Assert.Empty(registry.Available());

        _web.Files.Clear(); // offline
        var restarted = Manager(fresh: true);
        Assert.False(restarted.IsUsable("sample.hellogame"));
        var again = Registry(restarted);
        await again.LoadCachedAsync();
        Assert.NotNull(again.Current);
        Assert.False(await again.RefreshAsync());
        Assert.False(restarted.IsUsable("sample.hellogame"));

        // Revoking the publisher's key also removes their verified status.
        _web.Files["https://cdn.registry.test/sample.hellogame-1.0.0.mitplugin"] = package;
        Publish(Index(now.AddMinutes(3), sha, package.Length, new RegistryRevocations { PublisherKeys = [_publisher.KeyId] }));
        Assert.True(await again.RefreshAsync());
        Assert.Equal("Its publisher's signing key was revoked.", restarted.Get("sample.hellogame")!.Revoked);
        Assert.Equal("Signed by an unverified publisher", restarted.Get("sample.hellogame")!.Trust);
    }

    private static void CopyDir(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeRegistry : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Files.TryGetValue(request.RequestUri!.AbsoluteUri, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Mojang (launcher, version manifest, Java runtimes), Fabric meta and NeoForge's Maven with their real shapes; anything
/// else goes to <paramref name="fallback"/> (e.g. the fake Modrinth). No real network is used.
/// </summary>
public sealed class FakeMinecraftWeb(HttpMessageHandler fallback) : DelegatingHandler(fallback)
{
    public const string LauncherBytes = "fake Mojang-signed launcher";

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The bytes served as the Java runtime's bin/java.exe (tests can serve a real program).</summary>
    public byte[] JavaExe { get; set; } = "fake java"u8.ToArray();

    /// <summary>Serve Java files that don't match Mojang's published SHA-1.</summary>
    public bool CorruptJava { get; set; }

    private readonly Dictionary<string, byte[]> _javaFiles = new()
    {
        ["bin/javaw.exe"] = "fake javaw"u8.ToArray(),
        ["lib/modules"] = Encoding.UTF8.GetBytes(new string('m', 5000)),
    };

    public static readonly byte[] NeoForgeInstaller = "fake neoforge installer jar"u8.ToArray();

    /// <summary>Signer check used in place of Windows Authenticode: only the fake launcher counts as signed by Mojang.</summary>
    public static string? Signer(string path) => File.ReadAllText(path) == LauncherBytes ? "Mojang AB" : null;

    private Dictionary<string, byte[]> JavaFiles => new(_javaFiles) { ["bin/java.exe"] = JavaExe };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var url = uri.AbsoluteUri;
        Requests.Enqueue(url);
        object? json = null;
        byte[]? bytes = null;
        string? text = null;
        switch (uri.Host)
        {
            case "launcher.mojang.com" when uri.AbsolutePath == "/download/Minecraft.exe":
                bytes = Encoding.UTF8.GetBytes(LauncherBytes);
                break;
            case "piston-meta.mojang.com" when uri.AbsolutePath == "/mc/game/version_manifest_v2.json":
                json = new { versions = new[] { new { id = "1.21.1", type = "release", url = "https://piston-meta.mojang.com/v1/packages/aa/1.21.1.json", sha1 = new string('a', 40) } } };
                break;
            case "piston-meta.mojang.com" when uri.AbsolutePath == "/v1/packages/aa/1.21.1.json":
                json = new { id = "1.21.1", javaVersion = new { component = "java-runtime-delta", majorVersion = 21 } };
                break;
            case "launchermeta.mojang.com" when uri.AbsolutePath.EndsWith("/all.json", StringComparison.Ordinal):
                json = new Dictionary<string, object>
                {
                    ["windows-x64"] = new Dictionary<string, object>
                    {
                        ["java-runtime-delta"] = new[] { new { manifest = new { sha1 = new string('b', 40), size = 1, url = "https://piston-meta.mojang.com/v1/packages/bb/manifest.json" }, version = new { name = "21.0.3" } } },
                    },
                };
                break;
            case "piston-meta.mojang.com" when uri.AbsolutePath == "/v1/packages/bb/manifest.json":
                var files = new Dictionary<string, object> { ["bin"] = new { type = "directory" } };
                foreach (var (path, content) in JavaFiles)
                {
                    var sha1 = Convert.ToHexStringLower(SHA1.HashData(content));
                    files[path] = new { type = "file", executable = path.EndsWith(".exe", StringComparison.Ordinal), downloads = new { raw = new { sha1, size = content.Length, url = $"https://piston-data.mojang.com/v1/objects/{sha1}/{Path.GetFileName(path)}" } } };
                }

                json = new { files };
                break;
            case "piston-data.mojang.com":
                var file = JavaFiles.Values.FirstOrDefault(c => uri.AbsolutePath.Contains(Convert.ToHexStringLower(SHA1.HashData(c)), StringComparison.Ordinal));
                bytes = file is null ? null : CorruptJava ? [.. file, 0x42] : file;
                break;
            case "meta.fabricmc.net" when uri.AbsolutePath == "/v2/versions/loader/1.21.1":
                json = new[] { new { loader = new { version = "0.17.0-beta.1", stable = false } }, new { loader = new { version = "0.16.9", stable = true } } };
                break;
            case "meta.fabricmc.net" when uri.AbsolutePath == "/v2/versions/loader/1.21.1/0.16.9/profile/json":
                json = new { id = "fabric-loader-0.16.9-1.21.1", inheritsFrom = "1.21.1", mainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient" };
                break;
            case "maven.neoforged.net" when uri.AbsolutePath.EndsWith("/maven-metadata.xml", StringComparison.Ordinal):
                text = "<metadata><versioning><versions><version>20.4.237</version><version>21.1.77</version><version>21.1.80-beta</version><version>21.10.3</version></versions></versioning></metadata>";
                break;
            case "maven.neoforged.net" when uri.AbsolutePath.EndsWith("-installer.jar.sha1", StringComparison.Ordinal):
                text = Convert.ToHexStringLower(SHA1.HashData(NeoForgeInstaller));
                break;
            case "maven.neoforged.net" when uri.AbsolutePath.EndsWith("/21.1.77/neoforge-21.1.77-installer.jar", StringComparison.Ordinal):
                bytes = NeoForgeInstaller;
                break;
            case "launcher.mojang.com" or "piston-meta.mojang.com" or "launchermeta.mojang.com" or "meta.fabricmc.net" or "maven.neoforged.net":
                break;
            default:
                return base.SendAsync(request, cancellationToken);
        }

        if (json is not null)
        {
            text = JsonSerializer.Serialize(json);
        }

        return Task.FromResult(text is not null
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") }
            : bytes is not null
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public int Count(string fragment) => Requests.Count(r => r.Contains(fragment, StringComparison.Ordinal));
}

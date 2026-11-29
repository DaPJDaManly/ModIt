using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ModIt.Platform.Windows;

namespace ModIt.Plugins.Tests;

/// <summary>The signer check used to verify downloads published only as signed files (e.g. the Minecraft launcher).</summary>
[SupportedOSPlatform("windows")]
public sealed class AuthenticodeSignerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "modit-tests", "sig-" + Guid.NewGuid().ToString("N")[..10]);

    public AuthenticodeSignerTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void SignedFile_HasItsSigner_AndAnyChangeOrNoSignatureMeansNone()
    {
        var signed = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "coreclr.dll"); // the .NET runtime is Authenticode-signed
        Assert.False(string.IsNullOrEmpty(AuthenticodeSigner.SignerOf(signed))); // a Microsoft certificate (currently named ".NET")

        var tampered = Path.Combine(_dir, "coreclr.dll");
        var bytes = File.ReadAllBytes(signed);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(tampered, bytes);
        Assert.Null(AuthenticodeSigner.SignerOf(tampered));

        var unsigned = Path.Combine(_dir, "plain.exe");
        File.WriteAllText(unsigned, "MZ not really a program");
        Assert.Null(AuthenticodeSigner.SignerOf(unsigned));
        Assert.Null(AuthenticodeSigner.SignerOf(Path.Combine(_dir, "missing.exe")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

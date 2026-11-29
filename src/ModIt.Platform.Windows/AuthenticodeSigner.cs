using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace ModIt.Platform.Windows;

/// <summary>
/// Who signed a file, checked by Windows itself (WinVerifyTrust: a valid Authenticode signature chaining to a trusted
/// root, not revoked, the file unchanged since signing). Used to verify downloads that are only published signed, such
/// as a game's official launcher.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class AuthenticodeSigner
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>The signer certificate's common name if the signature is valid and trusted; otherwise null.</summary>
    public static string? SignerOf(string path)
    {
        if (!File.Exists(path) || !IsTrusted(path))
        {
            return null;
        }

        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile is the supported way to read an Authenticode signer
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private static unsafe bool IsTrusted(string path)
    {
        fixed (char* file = path)
        {
            var fileInfo = new WinTrustFileInfo { CbStruct = (uint)sizeof(WinTrustFileInfo), FilePath = (nint)file };
            var data = new WinTrustData
            {
                CbStruct = (uint)sizeof(WinTrustData),
                UiChoice = 2,               // WTD_UI_NONE
                RevocationChecks = 1,       // WTD_REVOKE_WHOLECHAIN
                UnionChoice = 1,            // WTD_CHOICE_FILE
                File = (nint)(&fileInfo),
                StateAction = 1,            // WTD_STATEACTION_VERIFY
                ProvFlags = 0x80,           // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };
            var action = GenericVerifyV2;
            var result = WinVerifyTrust(-1, ref action, ref data);
            data.StateAction = 2;           // WTD_STATEACTION_CLOSE
            WinVerifyTrust(-1, ref action, ref data);
            return result == 0;
        }
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(nint hwnd, ref Guid action, ref WinTrustData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint CbStruct;
        public nint FilePath;
        public nint File;
        public nint KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint CbStruct;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public nint File;
        public uint StateAction;
        public nint StateData;
        public nint UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }
}

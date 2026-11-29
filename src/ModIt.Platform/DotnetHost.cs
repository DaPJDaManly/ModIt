using System.Runtime.InteropServices;

namespace ModIt.Platform;

/// <summary>
/// The dotnet host used to start plugins (they're .NET programs running in their own sandboxed processes).
/// Looked up next to the runtime ModIt itself runs on (a portable build ships a private one in its "dotnet"
/// folder), then DOTNET_ROOT, then the standard install location.
/// </summary>
public static class DotnetHost
{
    private static readonly Lazy<string> Found = new(Find);

    /// <summary>Throws FileNotFoundException with an explanation when no dotnet host exists.</summary>
    public static string Path => Found.Value;

    private static string Find()
    {
        var exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var candidates = new List<string>();

        // .../dotnet/shared/Microsoft.NETCore.App/<version>/ → .../dotnet/dotnet(.exe)
        candidates.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", exeName)));
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } fromEnv)
        {
            candidates.Add(System.IO.Path.Combine(fromEnv, exeName));
        }

        if (OperatingSystem.IsWindows())
        {
            candidates.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", exeName));
        }
        else
        {
            candidates.AddRange(["/usr/share/dotnet/dotnet", "/usr/lib/dotnet/dotnet", "/usr/local/share/dotnet/dotnet"]);
        }

        return candidates.FirstOrDefault(File.Exists)
               ?? throw new FileNotFoundException(
                   "Plugins can't start: no .NET runtime was found for them. Use the portable ModIt build (it includes one) or install the .NET 10 Runtime.");
    }
}

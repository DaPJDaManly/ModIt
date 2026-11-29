using System.Runtime.InteropServices;

namespace ModIt.Platform;

/// <summary>Locates the dotnet host executable for the runtime ModIt itself runs on (used to start .NET plugins).</summary>
public static class DotnetHost
{
    public static string Path { get; } = Find();

    private static string Find()
    {
        // .../dotnet/shared/Microsoft.NETCore.App/<version>/ → .../dotnet/dotnet(.exe)
        var runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(runtimeDir, "..", "..", ".."));
        var exe = System.IO.Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (File.Exists(exe))
        {
            return exe;
        }

        var fromEnv = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(fromEnv))
        {
            exe = System.IO.Path.Combine(fromEnv, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            if (File.Exists(exe))
            {
                return exe;
            }
        }

        throw new FileNotFoundException("Could not locate the dotnet host executable needed to run plugins.");
    }
}

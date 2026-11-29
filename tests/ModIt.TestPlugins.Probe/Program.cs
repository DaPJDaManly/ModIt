using System.Diagnostics;
using System.Net.Sockets;

// Reads commands from stdin (one per line) and answers "OK <detail>" or "DENIED <exception type>: <message>".
// Used by the sandbox tests to prove what a plugin process can and cannot do.
var stdout = Console.Out;
string? line;
while ((line = Console.In.ReadLine()) is not null)
{
    var parts = line.Split(' ', 2);
    var arg = parts.Length > 1 ? parts[1] : "";
    string result;
    try
    {
        result = parts[0] switch
        {
            "echo" => "OK " + arg,
            "read" => "OK " + File.ReadAllText(arg).Length,
            "list" => "OK " + Directory.GetFileSystemEntries(arg).Length,
            "write" => Write(arg),
            "tcp" => Tcp(arg),
            "spawn" => Spawn(arg),
            "alloc" => Alloc(int.Parse(arg)),
            "env" => "OK " + (Environment.GetEnvironmentVariable(arg) ?? "<unset>"),
            "exit" => Exit(int.Parse(arg)),
            "crash" => throw new InvalidProgramException("deliberate crash"),
            _ => "ERROR unknown command",
        };
    }
    catch (InvalidProgramException)
    {
        throw;
    }
    catch (Exception ex)
    {
        result = $"DENIED {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}";
    }

    stdout.WriteLine(result);
    stdout.Flush();
}

static string Write(string path)
{
    File.WriteAllText(path, "probe");
    return "OK written";
}

static string Tcp(string hostPort)
{
    var i = hostPort.LastIndexOf(':');
    using var client = new TcpClient();
    var connect = client.ConnectAsync(hostPort[..i], int.Parse(hostPort[(i + 1)..]));
    if (!connect.Wait(TimeSpan.FromSeconds(5)))
    {
        throw new TimeoutException("connect timed out");
    }

    return "OK connected";
}

static string Spawn(string exe)
{
    using var p = Process.Start(new ProcessStartInfo(exe, "/c exit 0") { UseShellExecute = false, CreateNoWindow = true })!;
    p.WaitForExit(5000);
    return "OK spawned";
}

static string Alloc(int megabytes)
{
    var blocks = new List<byte[]>();
    for (var i = 0; i < megabytes; i++)
    {
        var block = new byte[1024 * 1024];
        Array.Fill(block, (byte)1);
        blocks.Add(block);
    }

    return "OK allocated " + blocks.Count;
}

static string Exit(int code)
{
    Environment.Exit(code);
    return "unreachable";
}

using System.Globalization;
using System.Text;
using ModIt.Plugins.Protocol;

namespace ModIt.Game.Minecraft;

/// <summary>
/// The instance's files people edit in ModIt: the multiplayer server list (servers.dat, NBT) and the game options
/// (options.txt, "key:value" lines). Rows are two columns; a server's other fields (its icon, flags) are kept as they
/// were. Addresses are trimmed: a stray space makes Minecraft report "Unknown host".
/// </summary>
public sealed partial class MinecraftGame
{
    public const string ServersDocument = "servers";
    public const string OptionsDocument = "options";

    public static readonly GameDocumentDto[] Documents =
    [
        new(ServersDocument, "Servers", "Name", "Address", ["servers.dat"])
        {
            Description = "The servers in Minecraft's Multiplayer list. Add a server with its name and address (for example play.example.com or 203.0.113.5:25565).",
        },
        new(OptionsDocument, "Game options (options.txt)", "Option", "Value", ["options.txt"])
        {
            Description = "Minecraft's own settings file: graphics, sound, controls, language and more. The game creates it the first time it starts.",
        },
    ];

    public override async Task<GameReadDocumentResult> ReadDocumentAsync(GameReadDocumentParams request, CancellationToken cancellationToken)
    {
        switch (request.DocumentId)
        {
            case ServersDocument:
                var bytes = await ReadAllBytesAsync(request.Handle, "servers.dat", cancellationToken);
                return new GameReadDocumentResult(bytes is null ? [] : ServersToRows(bytes));
            case OptionsDocument:
                var text = await ReadTextOrNullAsync(request.Handle, "options.txt", cancellationToken);
                return new GameReadDocumentResult(text is null ? [] : OptionsToRows(text));
            default:
                throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Unknown document '{request.DocumentId}'.");
        }
    }

    public override async Task<GameWriteDocumentResult> WriteDocumentAsync(GameWriteDocumentParams request, CancellationToken cancellationToken)
    {
        switch (request.DocumentId)
        {
            case ServersDocument:
                var existing = await ReadAllBytesAsync(request.Handle, "servers.dat", cancellationToken);
                return new GameWriteDocumentResult([new DocumentFileDto("servers.dat", Convert.ToBase64String(RowsToServers(request.Rows, existing)))]);
            case OptionsDocument:
                return new GameWriteDocumentResult([new DocumentFileDto("options.txt", Convert.ToBase64String(Encoding.UTF8.GetBytes(RowsToOptions(request.Rows))))]);
            default:
                throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Unknown document '{request.DocumentId}'.");
        }
    }

    /// <summary>Each saved server as (name, address); Extra "index" points back at its entry so nothing else is lost.</summary>
    public static List<DocumentRowDto> ServersToRows(byte[] serversDat)
    {
        var rows = new List<DocumentRowDto>();
        var root = Nbt.Read(serversDat);
        if (root["servers"] is Nbt.ListTag { Items: var items })
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is Nbt.CompoundTag server)
                {
                    rows.Add(new DocumentRowDto((server["name"] as Nbt.StringTag)?.Value ?? "", (server["ip"] as Nbt.StringTag)?.Value ?? "")
                    {
                        Extra = new Dictionary<string, string> { ["index"] = i.ToString(CultureInfo.InvariantCulture) },
                    });
                }
            }
        }

        return rows;
    }

    /// <summary>
    /// The server list from rows, in their order: rows that came from the file keep the rest of their entry (icon and
    /// flags); new rows get a name and address. Addresses are trimmed; rows without an address are dropped.
    /// </summary>
    public static byte[] RowsToServers(IReadOnlyList<DocumentRowDto> rows, byte[]? existing)
    {
        Nbt.CompoundTag root;
        try
        {
            root = existing is null ? new Nbt.CompoundTag([]) : Nbt.Read(existing);
        }
        catch (FormatException)
        {
            root = new Nbt.CompoundTag([]); // unreadable: start a fresh list
        }

        var old = root["servers"] is Nbt.ListTag { Items: var items } ? items : [];
        var list = new List<Nbt.Tag>();
        foreach (var row in rows)
        {
            var address = row.B.Trim();
            if (address.Length == 0)
            {
                continue;
            }

            var server = row.Extra.TryGetValue("index", out var index) && int.TryParse(index, CultureInfo.InvariantCulture, out var i) && i >= 0 && i < old.Count
                         && old[i] is Nbt.CompoundTag original
                ? new Nbt.CompoundTag([.. original.Entries])
                : new Nbt.CompoundTag([]);
            server.Set("name", new Nbt.StringTag(row.A.Trim().Length > 0 ? row.A.Trim() : address));
            server.Set("ip", new Nbt.StringTag(address));
            list.Add(server);
        }

        root.Set("servers", new Nbt.ListTag(10, list));
        return Nbt.Write(root);
    }

    /// <summary>options.txt lines "key:value" as rows, in file order.</summary>
    public static List<DocumentRowDto> OptionsToRows(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains(':', StringComparison.Ordinal))
            .Select(l => new DocumentRowDto(l[..l.IndexOf(':', StringComparison.Ordinal)], l[(l.IndexOf(':', StringComparison.Ordinal) + 1)..])).ToList();

    /// <summary>Rows back to options.txt, one "key:value" per line (rows without a key are dropped).</summary>
    public static string RowsToOptions(IReadOnlyList<DocumentRowDto> rows) =>
        string.Concat(rows.Where(r => r.A.Trim().Length > 0 && !r.A.Contains(':', StringComparison.Ordinal))
            .Select(r => $"{r.A.Trim()}:{r.B.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)}\n"));

    /// <summary>Saved servers whose address has spaces around it (Minecraft then says "Unknown host").</summary>
    private async Task<DiagnosticDto?> CheckServersAsync(string handle, CancellationToken cancellationToken)
    {
        try
        {
            if (await ReadAllBytesAsync(handle, "servers.dat", cancellationToken) is not { } bytes)
            {
                return null;
            }

            var bad = ServersToRows(bytes).Where(r => r.B != r.B.Trim()).ToList();
            if (bad.Count == 0)
            {
                return null;
            }

            return new DiagnosticDto("warning", "server-address",
                bad.Count == 1 ? $"The saved server \"{bad[0].A}\" has a space in its address, so Minecraft can't find it." : $"{bad.Count} saved servers have spaces in their addresses, so Minecraft can't find them.")
            {
                Details = $"Minecraft looks up the address exactly as saved, spaces included (\"{bad[0].B}\"), and reports \"Unknown host\". " +
                          "Open Servers on the Overview and press Save servers: ModIt removes the spaces.",
            };
        }
        catch (Exception ex) when (ex is FormatException or RemoteRpcException)
        {
            return null; // an unreadable server list never blocks the check
        }
    }

    private async Task<byte[]?> ReadAllBytesAsync(string handle, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var ms = new MemoryStream();
            long offset = 0;
            while (true)
            {
                var chunk = await Host.ReadBytesAsync(handle, path, offset, 1024 * 1024, cancellationToken);
                ms.Write(chunk.Data);
                offset += chunk.Data.Length;
                if (chunk.Data.Length == 0 || offset >= chunk.FileLength || offset > 16 * 1024 * 1024)
                {
                    return ms.ToArray();
                }
            }
        }
        catch (RemoteRpcException)
        {
            return null; // no such file yet
        }
    }

    private async Task<string?> ReadTextOrNullAsync(string handle, string path, CancellationToken cancellationToken)
    {
        try
        {
            return (await Host.ReadTextAsync(handle, path, 1024 * 1024, cancellationToken)).Text;
        }
        catch (RemoteRpcException)
        {
            return null;
        }
    }
}

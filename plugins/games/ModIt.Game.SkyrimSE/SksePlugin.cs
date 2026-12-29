using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Game.SkyrimSE;

/// <summary>
/// Which game versions an SKSE plugin (.dll) says it's for, read from the file itself the way SKSE does before loading
/// it, so a wrong one is noticed before the game is started. Nothing in the file is run.
/// </summary>
public static class SksePlugin
{
    /// <summary>Its entry points, and the version data SKSE needs since Skyrim 1.6 (null: none, or not readable).</summary>
    public sealed record Info(bool HasQuery, bool HasVersion, bool AnyVersion, IReadOnlyList<Version> Compatible);

    private const int HeadLength = 4096;
    private const int VersionDataLength = 848;

    /// <summary>What was read from files, by their first bytes and size (a header has the build's time stamp).</summary>
    private static readonly ConcurrentDictionary<string, Info?> Read = new(StringComparer.Ordinal);

    /// <summary>Reads part of a file: offset, length → bytes (fewer at its end).</summary>
    public delegate Task<byte[]> Reader(long offset, int length);

    /// <summary>Why SKSE won't load it in this game version; null when it will, or that can't be told.</summary>
    public static bool IsForAnotherVersion(Info plugin, Version game)
    {
        if (game.Minor < 6)
        {
            return !plugin.HasQuery && plugin.HasVersion; // only for 1.6 and later
        }

        return plugin.HasVersion ? !plugin.AnyVersion && plugin.Compatible.Count > 0 && !plugin.Compatible.Contains(game) : plugin.HasQuery;
    }

    public static async Task<IReadOnlyDictionary<string, Info>> ReadAllAsync(IHostApi host, string handle, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in paths.Chunk(500))
        {
            var heads = await host.ReadBytesManyAsync(handle, batch, 0, HeadLength, cancellationToken);
            for (var i = 0; i < batch.Length; i++)
            {
                if (heads[i] is not { } head)
                {
                    continue;
                }

                var path = batch[i];
                var key = $"{head.FileLength}:{Convert.ToHexString(SHA256.HashData(head.Data))}";
                if (!Read.TryGetValue(key, out var info))
                {
                    try
                    {
                        info = await ParseAsync(head.Data, async (offset, length) => (await host.ReadBytesAsync(handle, path, offset, length, cancellationToken)).Data);
                    }
                    catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or RemoteRpcException)
                    {
                        info = null; // not a file this can read: SKSE's log says what's wrong with it
                    }

                    Read[key] = info;
                }

                if (info is not null)
                {
                    result[path] = info;
                }
            }
        }

        return result;
    }

    /// <summary>Reads a 64-bit .dll's exports; null when it isn't one, or isn't an SKSE plugin.</summary>
    public static async Task<Info?> ParseAsync(byte[] head, Reader read)
    {
        static uint U32(byte[] b, long at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(checked((int)at), 4));
        static ushort U16(byte[] b, long at) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(checked((int)at), 2));

        if (head.Length < 0x40 || U16(head, 0) != 0x5A4D)
        {
            return null;
        }

        var pe = U32(head, 0x3C);
        if (pe > head.Length - 200 || U32(head, pe) != 0x4550 || U16(head, pe + 24) != 0x20B)
        {
            return null;
        }

        int sections = U16(head, pe + 6);
        var table = pe + 24 + U16(head, pe + 20);
        long? Offset(uint rva)
        {
            for (var s = 0; s < sections; s++)
            {
                var at = table + s * 40;
                uint start = U32(head, at + 12), size = U32(head, at + 16);
                if (rva >= start && rva - start < size)
                {
                    return (long)U32(head, at + 20) + rva - start;
                }
            }

            return null;
        }

        uint exportRva = U32(head, pe + 24 + 112), exportSize = U32(head, pe + 24 + 116);
        if (exportRva == 0 || exportSize is < 40 or > 1024 * 1024 || Offset(exportRva) is not { } exportAt)
        {
            return null;
        }

        var exports = await read(exportAt, (int)exportSize);
        uint names = Math.Min(U32(exports, 24), 10_000), functions = U32(exports, 28) - exportRva, nameTable = U32(exports, 32) - exportRva, ordinals = U32(exports, 36) - exportRva;
        var found = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (uint i = 0; i < names; i++)
        {
            var name = exports.AsSpan(checked((int)(U32(exports, nameTable + i * 4L) - exportRva)));
            if (name.StartsWith("SKSEPlugin_"u8))
            {
                found[Encoding.ASCII.GetString(name[..Math.Max(0, name.IndexOf((byte)0))])] = U32(exports, functions + U16(exports, ordinals + i * 2L) * 4L);
            }
        }

        if (found.Count == 0)
        {
            return null;
        }

        var hasQuery = found.ContainsKey("SKSEPlugin_Query");
        if (!found.TryGetValue("SKSEPlugin_Version", out var versionRva))
        {
            return new Info(hasQuery, false, false, []);
        }

        // SKSEPluginVersionData: … versionIndependence (776), compatibleVersions[16] (780, ends at the first 0).
        if (Offset(versionRva) is not { } versionAt || await read(versionAt, VersionDataLength) is not { Length: VersionDataLength } data || U32(data, 0) != 1)
        {
            return new Info(hasQuery, true, true, []); // filled in when it's loaded: can't be told from the file
        }

        var compatible = Enumerable.Range(0, 16).Select(i => U32(data, 780 + i * 4)).TakeWhile(v => v != 0)
            .Select(v => new Version((int)(v >> 24), (int)(v >> 16 & 0xFF), (int)(v >> 4 & 0xFFF))).ToList();
        return new Info(hasQuery, true, (U32(data, 776) & 3) != 0, compatible); // 1: Address Library, 2: signatures
    }
}

using System.Buffers.Binary;
using System.Text;

namespace ModIt.Game.SkyrimSE;

/// <summary>
/// The TES4 header record at the start of every .esm/.esp/.esl file:
///   "TES4" | uint32 data size | uint32 flags | uint32 form id | uint32 vcs | uint16 version | uint16 unknown (24 bytes),
/// then subrecords (4-char type, uint16 size, data). MAST subrecords name the plugin's masters (NUL-terminated).
/// Flags: 0x1 master (ESM), 0x80 localized, 0x200 light (ESL). Verified against Skyrim SE's own files.
/// </summary>
public sealed record PluginHeader(uint Flags, IReadOnlyList<string> Masters)
{
    public const uint MasterFlag = 0x1;
    public const uint LightFlag = 0x200;
    public const int HeaderSize = 24;

    /// <summary>The file format's version: 44 as Skyrim Special Edition's tools save it, lower from the original Skyrim's.</summary>
    public int FormVersion { get; init; }

    public bool IsMasterFlagged => (Flags & MasterFlag) != 0;

    public bool IsLightFlagged => (Flags & LightFlag) != 0;

    /// <summary>Returns the size of the header record's data, or null if the bytes don't start with a TES4 record.</summary>
    public static uint? DataSize(ReadOnlySpan<byte> first24)
    {
        if (first24.Length < HeaderSize || !first24[..4].SequenceEqual("TES4"u8))
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(first24[4..8]);
    }

    public static PluginHeader Parse(ReadOnlySpan<byte> header, ReadOnlySpan<byte> data)
    {
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        var masters = new List<string>();
        var pos = 0;
        uint? bigSize = null;
        while (pos + 6 <= data.Length)
        {
            var type = Encoding.ASCII.GetString(data.Slice(pos, 4));
            int size = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 4, 2));
            pos += 6;
            if (bigSize is { } big)
            {
                size = (int)big; // previous XXXX subrecord carried the real size
                bigSize = null;
            }

            if (pos + size > data.Length)
            {
                break;
            }

            if (type == "XXXX" && size == 4)
            {
                bigSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
            }
            else if (type == "MAST")
            {
                var raw = data.Slice(pos, size);
                var nul = raw.IndexOf((byte)0);
                masters.Add(Encoding.Latin1.GetString(nul >= 0 ? raw[..nul] : raw));
            }

            pos += size;
        }

        return new PluginHeader(flags, masters) { FormVersion = BinaryPrimitives.ReadUInt16LittleEndian(header[20..22]) };
    }
}

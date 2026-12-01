using System.Buffers.Binary;
using System.Text;

namespace ModIt.Game.Morrowind;

/// <summary>
/// The TES3 header record at the start of every Morrowind plugin (.esm, .esp, and OpenMW's .omwaddon/.omwgame):
///   "TES3" | uint32 data size | uint32 unused | uint32 flags (16 bytes),
/// then subrecords (4-char type, uint32 size, data): HEDR, then a MAST (NUL-terminated name) and DATA (master's size)
/// for each master.
/// </summary>
public sealed record Tes3Header(IReadOnlyList<string> Masters)
{
    public const int HeaderSize = 16;

    /// <summary>The size of the header record's data, or null if the bytes don't start with a TES3 record.</summary>
    public static uint? DataSize(ReadOnlySpan<byte> first16)
    {
        if (first16.Length < HeaderSize || !first16[..4].SequenceEqual("TES3"u8))
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(first16[4..8]);
    }

    public static Tes3Header Parse(ReadOnlySpan<byte> data)
    {
        var masters = new List<string>();
        var pos = 0;
        while (pos + 8 <= data.Length)
        {
            var type = Encoding.ASCII.GetString(data.Slice(pos, 4));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4));
            pos += 8;
            if (size > data.Length - pos)
            {
                break;
            }

            if (type == "MAST")
            {
                var raw = data.Slice(pos, (int)size);
                var nul = raw.IndexOf((byte)0);
                masters.Add(Encoding.Latin1.GetString(nul >= 0 ? raw[..nul] : raw));
            }

            pos += (int)size;
        }

        return new Tes3Header(masters);
    }
}

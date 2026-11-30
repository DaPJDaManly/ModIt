using System.Buffers.Binary;
using System.Text;

namespace ModIt.Game.Minecraft;

/// <summary>
/// Minecraft's NBT format (uncompressed, big-endian), enough to read and rewrite files like servers.dat without losing
/// anything: every tag is kept as read, so unknown fields (a server's icon, flags) survive a rewrite.
/// </summary>
public static class Nbt
{
    public abstract record Tag(byte Type);

    public sealed record ValueTag(byte Type, byte[] Raw) : Tag(Type);

    public sealed record StringTag(string Value) : Tag(8);

    public sealed record ListTag(byte ElementType, List<Tag> Items) : Tag(9);

    public sealed record CompoundTag(List<(string Name, Tag Value)> Entries) : Tag(10)
    {
        public Tag? this[string name] => Entries.FirstOrDefault(e => e.Name == name).Value;

        public void Set(string name, Tag value)
        {
            var i = Entries.FindIndex(e => e.Name == name);
            if (i >= 0)
            {
                Entries[i] = (name, value);
            }
            else
            {
                Entries.Add((name, value));
            }
        }
    }

    /// <summary>The root compound of an NBT file (its name is usually empty).</summary>
    public static CompoundTag Read(byte[] data)
    {
        var pos = 0;
        if (data.Length < 3 || data[0] != 10)
        {
            throw new FormatException("Not an NBT file.");
        }

        pos++;
        ReadString(data, ref pos);
        return (CompoundTag)ReadPayload(data, ref pos, 10, 0);
    }

    public static byte[] Write(CompoundTag root)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(10);
        WriteString(ms, "");
        WritePayload(ms, root);
        return ms.ToArray();
    }

    private static Tag ReadPayload(byte[] d, ref int pos, byte type, int depth)
    {
        if (depth > 64)
        {
            throw new FormatException("NBT nested too deeply.");
        }

        switch (type)
        {
            case 1: return Raw(d, ref pos, 1, type);
            case 2: return Raw(d, ref pos, 2, type);
            case 3: return Raw(d, ref pos, 4, type);
            case 4: return Raw(d, ref pos, 8, type);
            case 5: return Raw(d, ref pos, 4, type);
            case 6: return Raw(d, ref pos, 8, type);
            case 7: return Raw(d, ref pos, 4 + Length(d, pos, 1), type);
            case 8: return new StringTag(ReadString(d, ref pos));
            case 9:
            {
                Need(d, pos, 5);
                var elementType = d[pos];
                var count = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(pos + 1));
                pos += 5;
                if (count < 0 || count > 100_000)
                {
                    throw new FormatException("Bad NBT list.");
                }

                var items = new List<Tag>(count);
                for (var i = 0; i < count; i++)
                {
                    items.Add(ReadPayload(d, ref pos, elementType, depth + 1));
                }

                return new ListTag(elementType, items);
            }

            case 10:
            {
                var entries = new List<(string, Tag)>();
                while (true)
                {
                    Need(d, pos, 1);
                    var t = d[pos++];
                    if (t == 0)
                    {
                        return new CompoundTag(entries);
                    }

                    var name = ReadString(d, ref pos);
                    entries.Add((name, ReadPayload(d, ref pos, t, depth + 1)));
                }
            }

            case 11: return Raw(d, ref pos, 4 + Length(d, pos, 4), type);
            case 12: return Raw(d, ref pos, 4 + Length(d, pos, 8), type);
            default: throw new FormatException($"Unknown NBT tag {type}.");
        }
    }

    private static int Length(byte[] d, int pos, int itemSize)
    {
        Need(d, pos, 4);
        var n = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(pos));
        return n is < 0 or > 16_000_000 ? throw new FormatException("Bad NBT array.") : n * itemSize;
    }

    private static ValueTag Raw(byte[] d, ref int pos, int length, byte type)
    {
        Need(d, pos, length);
        var raw = d.AsSpan(pos, length).ToArray();
        pos += length;
        return new ValueTag(type, raw);
    }

    private static string ReadString(byte[] d, ref int pos)
    {
        Need(d, pos, 2);
        var length = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(pos));
        pos += 2;
        Need(d, pos, length);
        var s = Encoding.UTF8.GetString(d, pos, length); // Java's modified UTF-8 matches UTF-8 for ordinary text
        pos += length;
        return s;
    }

    private static void Need(byte[] d, int pos, int count)
    {
        if (pos + count > d.Length || count < 0)
        {
            throw new FormatException("The NBT file is cut short.");
        }
    }

    private static void WritePayload(Stream s, Tag tag)
    {
        switch (tag)
        {
            case ValueTag v:
                s.Write(v.Raw);
                break;
            case StringTag str:
                WriteString(s, str.Value);
                break;
            case ListTag list:
                s.WriteByte(list.Items.Count == 0 ? (byte)0 : list.ElementType);
                Span<byte> count = stackalloc byte[4];
                BinaryPrimitives.WriteInt32BigEndian(count, list.Items.Count);
                s.Write(count);
                foreach (var item in list.Items)
                {
                    WritePayload(s, item);
                }

                break;
            case CompoundTag compound:
                foreach (var (name, value) in compound.Entries)
                {
                    s.WriteByte(value.Type);
                    WriteString(s, name);
                    WritePayload(s, value);
                }

                s.WriteByte(0);
                break;
        }
    }

    private static void WriteString(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > ushort.MaxValue)
        {
            throw new FormatException("Text too long for NBT.");
        }

        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)bytes.Length);
        s.Write(length);
        s.Write(bytes);
    }
}

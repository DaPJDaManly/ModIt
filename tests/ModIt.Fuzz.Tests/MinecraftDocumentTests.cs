using System.Text;
using ModIt.Game.Minecraft;
using ModIt.Plugins.Protocol;

namespace ModIt.Fuzz.Tests;

/// <summary>The instance files edited in ModIt: Minecraft's server list (servers.dat, NBT) and options.txt.</summary>
public sealed class MinecraftDocumentTests
{
    /// <summary>A servers.dat as Minecraft writes it: a server with an icon and flags, and one with a stray space.</summary>
    private static byte[] ServersDat()
    {
        static Nbt.Tag Byte(byte b) => new Nbt.ValueTag(1, [b]);
        var withIcon = new Nbt.CompoundTag([("icon", new Nbt.StringTag("iVBORw0KGgo=")), ("ip", new Nbt.StringTag("play.example.com")), ("name", new Nbt.StringTag("Example")), ("acceptTextures", Byte(1))]);
        var spaced = new Nbt.CompoundTag([("ip", new Nbt.StringTag("tj-habits.tun.ply.gg ")), ("name", new Nbt.StringTag("Friends"))]);
        return Nbt.Write(new Nbt.CompoundTag([("servers", new Nbt.ListTag(10, [withIcon, spaced]))]));
    }

    [Fact]
    public void Servers_RoundTrip_KeepingIcons_AndTrimmingAddresses()
    {
        var rows = MinecraftGame.ServersToRows(ServersDat());
        Assert.Equal([("Example", "play.example.com"), ("Friends", "tj-habits.tun.ply.gg ")], rows.Select(r => (r.A, r.B)));

        // Edit: keep both (the second one's address gets trimmed), add a new server at the top.
        var edited = new List<DocumentRowDto> { new("Our server", " 203.0.113.5:25565 ") };
        edited.AddRange(rows);
        var written = MinecraftGame.RowsToServers(edited, ServersDat());

        var root = Nbt.Read(written);
        var servers = Assert.IsType<Nbt.ListTag>(root["servers"]).Items.Cast<Nbt.CompoundTag>().ToList();
        Assert.Equal(["203.0.113.5:25565", "play.example.com", "tj-habits.tun.ply.gg"], servers.Select(s => ((Nbt.StringTag)s["ip"]!).Value));
        Assert.Equal("iVBORw0KGgo=", ((Nbt.StringTag)servers[1]["icon"]!).Value); // the icon survives
        Assert.Equal([1], ((Nbt.ValueTag)servers[1]["acceptTextures"]!).Raw);
        Assert.Null(servers[0]["icon"]);

        // Removing every server leaves an empty list that reads back fine; no file at all starts a fresh one.
        Assert.Empty(MinecraftGame.ServersToRows(MinecraftGame.RowsToServers([], written)));
        Assert.Single(MinecraftGame.ServersToRows(MinecraftGame.RowsToServers([new("Solo", "localhost")], null)));
    }

    [Fact]
    public void Options_RoundTrip()
    {
        const string text = "version:3955\r\nfov:0.0\nlang:en_us\nkey_key.attack:key.mouse.left\nresourcePacks:[\"vanilla\",\"file/Faithful.zip\"]\n";
        var rows = MinecraftGame.OptionsToRows(text);
        Assert.Equal(5, rows.Count);
        Assert.Equal(("resourcePacks", "[\"vanilla\",\"file/Faithful.zip\"]"), (rows[4].A, rows[4].B)); // only the first ':' splits
        rows[1] = new DocumentRowDto("fov", "0.5");
        rows.Add(new DocumentRowDto("", "ignored"));
        var written = MinecraftGame.RowsToOptions(rows);
        Assert.Equal("version:3955\nfov:0.5\nlang:en_us\nkey_key.attack:key.mouse.left\nresourcePacks:[\"vanilla\",\"file/Faithful.zip\"]\n", written);
    }

    [Fact]
    public void BrokenNbt_IsRejected_NotCrashing()
    {
        var good = ServersDat();
        for (var cut = 1; cut < good.Length; cut += 7)
        {
            Assert.Throws<FormatException>(() => Nbt.Read(good[..cut]));
        }

        Assert.Throws<FormatException>(() => Nbt.Read(Encoding.UTF8.GetBytes("not nbt")));
        Assert.NotEmpty(MinecraftGame.RowsToServers([new("A", "a.example")], [1, 2, 3])); // unreadable file: a fresh list
    }
}

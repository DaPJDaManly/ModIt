using System.Drawing;
using System.Drawing.Drawing2D;
using static SkinArt.Art;

#pragma warning disable CA1416 // Windows-only tool

namespace SkinArt;

/// <summary>
/// 90s Cyberhacker: a mainframe workstation in green phosphor. The background has circuit traces, a glyph field, a
/// wireframe globe and terrain, a console session, a hex dump, coordinates and ASCII art; two transparent pieces
/// decorate the sidebar (a readout panel) and the page corner (a network map, a wireframe cube, a sweep). Everything
/// is fictional and static: no real status, no claims of activity.
/// </summary>
internal static class HackerArt
{
    private const int W = 1920, H = 1200;
    private static readonly Color Phosphor = Color.FromArgb(0x39, 0xFF, 0x7A);

    private static Color P(int alpha) => WithAlpha(Phosphor, alpha);

    public static void Make(string dir)
    {
        using (var b = Background())
        {
            SaveJpeg(b, dir, "hacker.jpg", 80);
        }

        using (var rail = Rail())
        {
            SavePng(rail, dir, "hacker-rail.png");
        }

        using (var corner = Corner())
        {
            SavePng(corner, dir, "hacker-corner.png");
        }
    }

    private static Font Mono(float px, FontStyle style = FontStyle.Regular) => new("Consolas", px, style, GraphicsUnit.Pixel);

    private static void Text(Graphics g, string text, float x, float y, int alpha, float px = 14, bool glow = false)
    {
        using var font = Mono(px);
        if (glow)
        {
            using var halo = new SolidBrush(P(alpha / 5));
            foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
            {
                g.DrawString(text, font, halo, x + dx, y + dy);
            }
        }

        using var brush = new SolidBrush(P(alpha));
        g.DrawString(text, font, brush, x, y);
    }

    private static void Lines(Graphics g, IEnumerable<string> lines, float x, float y, int alpha, float px = 14, float leading = 18)
    {
        foreach (var line in lines)
        {
            Text(g, line, x, y, alpha, px);
            y += leading;
        }
    }

    // ------------------------------------------------------------------ the background

    private static Bitmap Background()
    {
        var b = New(W, H);
        using var g = G(b);
        g.Clear(Color.FromArgb(0x01, 0x05, 0x02));
        Glow(g, W * 0.55f, H * 0.45f, 1150, Color.FromArgb(70, 0x06, 0x3C, 0x1A));

        using (var grid = new Pen(P(14), 1))
        {
            for (var x = 0; x < W; x += 40)
            {
                g.DrawLine(grid, x, 0, x, H);
            }

            for (var y = 0; y < H; y += 40)
            {
                g.DrawLine(grid, 0, y, W, y);
            }
        }

        Circuits(g, new Random(486));
        GlyphRain(g, new Random(1990));
        Globe(g, 1640, 250, 175, 70);
        Terrain(g);

        Lines(g,
        [
            "MF-9000 SYSTEM CONSOLE   REV 4.2   (C) 1994 NULL SECTOR SYSTEMS",
            "------------------------------------------------------------",
            "C:\\> SESSION /OPEN TERMINAL-07",
            "  HANDSHAKE ........ 0x7F3A  OK",
            "  CHANNEL .......... 14.400 BAUD",
            "  CIPHER ........... ROT-XIII",
            "C:\\> LIST /NODES",
            "  N-01  3F:A0:11:C2   IDLE",
            "  N-02  0B:7E:94:5D   IDLE",
            "  N-07  C4:19:E2:08   IDLE",
            "C:\\> _",
        ], 64, 70, 78);

        var rng = new Random(42);
        var hex = new List<string>();
        for (var row = 0; row < 14; row++)
        {
            var bytes = Enumerable.Range(0, 12).Select(_ => rng.Next(256)).ToArray();
            var ascii = new string(bytes.Select(v => v is >= 0x41 and <= 0x5A ? (char)v : '.').ToArray());
            hex.Add($"{row * 12:X4}:  {string.Join(' ', bytes.Select(v => v.ToString("X2")))}   {ascii}");
        }

        Lines(g, hex, 1290, 520, 52, 13, 17);

        Lines(g,
        [
            "LAT  51°28'38\"N",
            "LON  000°00'05\"W",
            "ALT  00350 M",
            "GRID 7F-21 / SECTOR 9",
        ], 1500, 432, 74, 13, 17);

        Lines(g,
        [
            "  .-----------.",
            "  | .-------. |",
            "  | | >_    | |",
            "  | |       | |",
            "  | '-------' |",
            "  '---.---.---'",
            "   ___|___|___",
            "  [___________]",
        ], 96, 560, 66, 14, 17);

        Lines(g,
        [
            "   +--------+",
            "  /|       /|",
            " +--------+ |",
            " | +------|-+",
            " |/       |/",
            " +--------+",
        ], 1720, 790, 60, 14, 17);

        // CRT: darker toward the corners and edges.
        using var vignette = new GraphicsPath();
        vignette.AddEllipse(-W * 0.22f, -H * 0.32f, W * 1.44f, H * 1.64f);
        using var vb = new PathGradientBrush(vignette) { CenterColor = Color.FromArgb(0, 0, 0, 0), SurroundColors = [Color.FromArgb(200, 0, 0, 0)] };
        g.FillRectangle(vb, 0, 0, W, H);
        return b;
    }

    private static void Circuits(Graphics g, Random rng)
    {
        const int step = 24;
        for (var t = 0; t < 46; t++)
        {
            var x = rng.Next(W / step) * step;
            var y = rng.Next(H / step) * step;
            var dir = rng.Next(4);
            var pts = new List<PointF> { new(x, y) };
            for (var s = 0; s < rng.Next(4, 12); s++)
            {
                var len = rng.Next(2, 9) * step;
                var (dx, dy) = dir switch { 0 => (1, 0), 1 => (0, 1), 2 => (-1, 0), _ => (0, -1) };
                if (rng.NextDouble() < 0.25) // a short 45° jog
                {
                    (dx, dy) = dx != 0 ? (dx, rng.Next(2) == 0 ? 1 : -1) : (rng.Next(2) == 0 ? 1 : -1, dy);
                    len /= 3;
                }

                x += dx * len;
                y += dy * len;
                pts.Add(new PointF(x, y));
                dir = (dir + (rng.Next(2) == 0 ? 1 : 3)) % 4;
            }

            var alpha = rng.Next(22, 46);
            using var pen = new Pen(Color.FromArgb(alpha, 0x22, 0xC8, 0x5E), rng.Next(2) == 0 ? 1.5f : 2.5f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts.ToArray());
            using var pad = new Pen(Color.FromArgb(alpha + 20, 0x39, 0xFF, 0x7A), 1.5f);
            foreach (var p in new[] { pts[0], pts[^1] })
            {
                g.DrawEllipse(pad, p.X - 4, p.Y - 4, 8, 8);
            }
        }

        // A few chips with pins.
        foreach (var (cx, cy, cw, ch) in new[] { (420, 640, 120, 70), (980, 140, 90, 90), (1180, 900, 140, 60), (300, 300, 70, 110) })
        {
            using var body = new Pen(P(55), 1.5f);
            g.DrawRectangle(body, cx, cy, cw, ch);
            using var pin = new Pen(P(45), 1.5f);
            for (var px = cx + 8; px < cx + cw - 4; px += 12)
            {
                g.DrawLine(pin, px, cy, px, cy - 8);
                g.DrawLine(pin, px, cy + ch, px, cy + ch + 8);
            }

            Text(g, $"U{cx % 97}", cx + 6, cy + 6, 60, 12);
        }
    }

    private static void GlyphRain(Graphics g, Random rng)
    {
        using var font = Mono(15);
        const string glyphs = "0123456789ABCDEF<>/\\|=+-*#:$%";
        for (var col = 0; col < W / 18; col++)
        {
            if (rng.NextDouble() < 0.62)
            {
                continue;
            }

            var x = col * 18;
            var start = rng.Next(-200, H);
            var length = rng.Next(8, 36);
            for (var i = 0; i < length; i++)
            {
                var y = start + i * 20;
                if (y < 0 || y > H)
                {
                    continue;
                }

                var fade = 1.0 - (double)i / length;
                var alpha = i == length - 1 ? 120 : (int)(12 + 52 * fade * fade);
                using var brush = new SolidBrush(i == length - 1 ? Color.FromArgb(alpha, 0xC8, 0xFF, 0xD8) : P(alpha));
                g.DrawString(glyphs[rng.Next(glyphs.Length)].ToString(), font, brush, x, y);
            }
        }
    }

    private static void Globe(Graphics g, float cx, float cy, float r, int alpha)
    {
        using var pen = new Pen(P(alpha), 1.2f);
        g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
        for (var lat = -60; lat <= 60; lat += 20)
        {
            var y = cy + r * MathF.Sin(lat * MathF.PI / 180);
            var w = r * MathF.Cos(lat * MathF.PI / 180);
            g.DrawEllipse(pen, cx - w, y - w * 0.18f, w * 2, w * 0.36f);
        }

        for (var lon = 0; lon < 180; lon += 22)
        {
            var w = r * MathF.Abs(MathF.Cos(lon * MathF.PI / 180));
            g.DrawEllipse(pen, cx - w, cy - r, w * 2, r * 2);
        }

        using var orbit = new Pen(P(alpha + 30), 1.5f) { DashStyle = DashStyle.Dash };
        var state = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(-18);
        g.DrawEllipse(orbit, -r * 1.45f, -r * 0.42f, r * 2.9f, r * 0.84f);
        g.Restore(state);
        using var dot = new SolidBrush(P(200));
        g.FillEllipse(dot, cx + r * 1.2f, cy - r * 0.62f, 7, 7);
        Text(g, "SAT-3", cx + r * 1.2f + 10, cy - r * 0.68f, 110, 12);
    }

    private static void Terrain(Graphics g)
    {
        // A wireframe landscape at the bottom, in perspective.
        var horizon = H * 0.74f;
        var rows = 18;
        var cols = 44;
        var pts = new PointF[rows, cols];
        for (var j = 0; j < rows; j++)
        {
            var depth = 1 - j / (float)(rows - 1); // 1 far, 0 near
            var y = horizon + (H - horizon) * MathF.Pow(1 - depth, 1.6f);
            var spread = 0.35f + 0.65f * (1 - depth);
            for (var i = 0; i < cols; i++)
            {
                var u = i / (float)(cols - 1) - 0.5f;
                var x = W * 0.5f + u * W * 1.4f * spread;
                var height = (float)(Math.Max(0, Fbm(i * 0.22, j * 0.3, 3)) * 160 * (0.4 + 0.6 * (1 - depth)));
                pts[j, i] = new PointF(x, y - height * (0.3f + 0.7f * (1 - depth)));
            }
        }

        for (var j = 0; j < rows; j++)
        {
            var depth = 1 - j / (float)(rows - 1);
            using var pen = new Pen(P((int)(22 + 50 * (1 - depth))), 1.2f);
            var row = new PointF[cols];
            for (var i = 0; i < cols; i++)
            {
                row[i] = pts[j, i];
            }

            g.DrawLines(pen, row);
            if (j > 0)
            {
                for (var i = 0; i < cols; i++)
                {
                    g.DrawLine(pen, pts[j - 1, i], pts[j, i]);
                }
            }
        }
    }

    // ------------------------------------------------------------------ the sidebar's readout panel

    private static Bitmap Rail()
    {
        const int w = 216, h = 260;
        var b = New(w, h);
        using var g = G(b);
        using var frame = new Pen(P(120), 1.2f);
        g.DrawRectangle(frame, 10, 10, w - 21, h - 21);
        using (var bg = new SolidBrush(Color.FromArgb(70, 0, 0x14, 0x06)))
        {
            g.FillRectangle(bg, 11, 11, w - 22, h - 22);
        }

        using (var tab = new SolidBrush(Color.FromArgb(0x02, 0x0A, 0x04)))
        {
            g.FillRectangle(tab, 20, 3, 92, 14);
        }

        Text(g, "UNIT-7 // AUX", 24, 2, 170, 12);
        var y = 28f;
        foreach (var (label, fill) in new[] { ("PHASE", 5), ("FLUX ", 3), ("ORBIT", 6), ("DRIFT", 2) })
        {
            Text(g, label, 22, y, 140, 12);
            for (var k = 0; k < 8; k++)
            {
                using var cell = new SolidBrush(P(k < fill ? 150 : 34));
                g.FillRectangle(cell, 74 + k * 14, y + 3, 10, 9);
            }

            y += 18;
        }

        // An oscilloscope trace.
        y += 4;
        using (var scope = new Pen(P(40), 1))
        {
            g.DrawRectangle(scope, 22, y, w - 46, 44);
            g.DrawLine(scope, 22, y + 22, w - 24, y + 22);
        }

        var trace = Enumerable.Range(0, 85).Select(i => new PointF(24 + i * 2, y + 22 - 16 * MathF.Sin(i * 0.33f) * MathF.Exp(-i * 0.012f) - 4 * MathF.Sin(i * 1.7f))).ToArray();
        using (var line = new Pen(P(190), 1.5f))
        {
            g.DrawLines(line, trace);
        }

        y += 54;
        Lines(g, ["7F 3A 00 C1 9E 04", "0x0042 : FFE0", "LAT 51.47 N", "SECTOR 9 // 7F-21"], 22, y, 120, 12, 16);
        y += 70;
        using (var blip = new SolidBrush(P(220)))
        {
            g.FillEllipse(blip, 22, y + 2, 6, 6);
        }

        Text(g, "LINK", 32, y - 2, 150, 12);
        return b;
    }

    // ------------------------------------------------------------------ the page corner: network map, cube, sweep

    private static Bitmap Corner()
    {
        const int w = 560, h = 340;
        var b = New(w, h);
        using var g = G(b);

        var nodes = new (string Name, PointF At)[]
        {
            ("N-01", new(70, 70)), ("N-02", new(190, 40)), ("N-03", new(160, 150)), ("N-04", new(290, 110)),
            ("N-05", new(60, 230)), ("N-06", new(230, 250)), ("N-07", new(360, 210)), ("CORE", new(300, 170)),
        };
        var links = new[] { (0, 1), (0, 2), (1, 3), (2, 7), (3, 7), (2, 4), (4, 5), (5, 7), (6, 7), (5, 6), (1, 2) };
        using (var link = new Pen(P(80), 1.2f) { DashStyle = DashStyle.Dot })
        {
            foreach (var (a, c) in links)
            {
                g.DrawLine(link, nodes[a].At, nodes[c].At);
            }
        }

        foreach (var (name, at) in nodes)
        {
            var core = name == "CORE";
            using var ring = new Pen(P(core ? 200 : 140), core ? 2 : 1.4f);
            var r = core ? 11 : 7;
            g.DrawEllipse(ring, at.X - r, at.Y - r, r * 2, r * 2);
            using var dot = new SolidBrush(P(core ? 220 : 160));
            g.FillEllipse(dot, at.X - 2.5f, at.Y - 2.5f, 5, 5);
            Text(g, name, at.X + r + 4, at.Y - 8, 150, 12);
        }

        // A wireframe cube.
        var cube = new[] { (-1, -1, -1), (1, -1, -1), (1, 1, -1), (-1, 1, -1), (-1, -1, 1), (1, -1, 1), (1, 1, 1), (-1, 1, 1) };
        PointF Project((int X, int Y, int Z) v)
        {
            var (ax, ay) = (0.6, 0.5);
            var x1 = v.X * Math.Cos(ax) - v.Z * Math.Sin(ax);
            var z1 = v.X * Math.Sin(ax) + v.Z * Math.Cos(ax);
            var y1 = v.Y * Math.Cos(ay) - z1 * Math.Sin(ay);
            return new PointF((float)(475 + x1 * 42), (float)(95 + y1 * 42));
        }

        using (var edge = new Pen(P(150), 1.4f))
        {
            foreach (var (a, c) in new[] { (0, 1), (1, 2), (2, 3), (3, 0), (4, 5), (5, 6), (6, 7), (7, 4), (0, 4), (1, 5), (2, 6), (3, 7) })
            {
                g.DrawLine(edge, Project(cube[a]), Project(cube[c]));
            }
        }

        Text(g, "OBJ 0x1F  ROT 34.4°", 418, 162, 130, 12);

        // A sweep, with three blips.
        var (sx, sy, sr) = (480f, 262f, 62f);
        using (var ring = new Pen(P(90), 1.2f))
        {
            g.DrawEllipse(ring, sx - sr, sy - sr, sr * 2, sr * 2);
            g.DrawEllipse(ring, sx - sr / 2, sy - sr / 2, sr, sr);
            g.DrawLine(ring, sx - sr, sy, sx + sr, sy);
            g.DrawLine(ring, sx, sy - sr, sx, sy + sr);
        }

        using (var wedge = new GraphicsPath())
        {
            wedge.AddPie(sx - sr, sy - sr, sr * 2, sr * 2, -70, 50);
            using var fill = new PathGradientBrush(wedge) { CenterPoint = new PointF(sx, sy), CenterColor = P(110), SurroundColors = [P(10)] };
            g.FillPath(fill, wedge);
        }

        using (var blip = new SolidBrush(P(220)))
        {
            foreach (var (bx, by) in new[] { (500f, 230f), (452f, 290f), (520f, 270f) })
            {
                g.FillEllipse(blip, bx - 3, by - 3, 6, 6);
            }
        }

        Lines(g, ["ROUTE  N-01 > N-03 > CORE", "HOPS   03     TTL 64", "PKT    0x00FF:0x0A3C"], 40, 290, 130, 12, 15);
        return b;
    }
}

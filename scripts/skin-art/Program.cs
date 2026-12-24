// Original background art for ModIt's skins, drawn procedurally (no photos, no existing artwork).
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

#pragma warning disable CA1416 // Windows-only tool

var outDir = args[0];
Directory.CreateDirectory(outDir);
const int W = 1920, H = 1200;

Save(Aero(), "aero.jpg");
Save(Synthwave(), "synthwave.jpg");
Save(Hacker(), "hacker.jpg");
Save(Kawaii(), "kawaii.jpg");
SaveScanlines(Path.Combine(outDir, "scanlines.png"));

void Save(Bitmap bmp, string name)
{
    var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
    using var p = new EncoderParameters(1);
    p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 84L);
    var path = Path.Combine(outDir, name);
    bmp.Save(path, jpeg, p);
    Console.WriteLine($"{name}: {new FileInfo(path).Length / 1024} KB");
    bmp.Dispose();
}

static Graphics G(Bitmap b)
{
    var g = Graphics.FromImage(b);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.CompositingQuality = CompositingQuality.HighQuality;
    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    return g;
}

static void VerticalGradient(Graphics g, Rectangle r, params (float Pos, Color Color)[] stops)
{
    using var brush = new LinearGradientBrush(r, stops[0].Color, stops[^1].Color, LinearGradientMode.Vertical);
    brush.InterpolationColors = new ColorBlend { Positions = stops.Select(s => s.Pos).ToArray(), Colors = stops.Select(s => s.Color).ToArray() };
    g.FillRectangle(brush, r);
}

static void Glow(Graphics g, float cx, float cy, float radius, Color centre)
{
    using var path = new GraphicsPath();
    path.AddEllipse(cx - radius, cy - radius, radius * 2, radius * 2);
    using var brush = new PathGradientBrush(path) { CenterColor = centre, SurroundColors = [Color.FromArgb(0, centre)] };
    g.FillPath(brush, path);
}

// ---------------------------------------------------------------- Frutiger Aero / Luna: sky, hills, bubbles, light
static Bitmap Aero()
{
    var b = new Bitmap(W, H);
    using var g = G(b);
    VerticalGradient(g, new Rectangle(0, 0, W, H),
        (0f, Color.FromArgb(0x6E, 0xB5, 0xEC)), (0.45f, Color.FromArgb(0xA9, 0xD9, 0xF6)), (0.72f, Color.FromArgb(0xDD, 0xF2, 0xFC)), (1f, Color.FromArgb(0xF0, 0xFA, 0xFE)));
    Glow(g, W * 0.82f, H * 0.12f, 520, Color.FromArgb(150, 255, 255, 235));

    // Soft light rays from the sun.
    for (var i = 0; i < 7; i++)
    {
        using var ray = new GraphicsPath();
        var a = -0.2 - i * 0.22;
        ray.AddPolygon([new PointF(W * 0.82f, H * 0.12f), new PointF((float)(W * 0.82 + Math.Cos(a) * 2600), (float)(H * 0.12 - Math.Sin(a) * 2600)),
            new PointF((float)(W * 0.82 + Math.Cos(a - 0.07) * 2600), (float)(H * 0.12 - Math.Sin(a - 0.07) * 2600))]);
        using var rb = new SolidBrush(Color.FromArgb(14, 255, 255, 255));
        g.FillPath(rb, ray);
    }

    // Wispy clouds.
    var rng = new Random(11);
    for (var i = 0; i < 9; i++)
    {
        var cx = (float)rng.Next(0, W);
        var cy = (float)rng.Next(60, (int)(H * 0.45));
        for (var j = 0; j < 6; j++)
        {
            Glow(g, cx + rng.Next(-160, 160), cy + rng.Next(-30, 30), rng.Next(70, 150), Color.FromArgb(70, 255, 255, 255));
        }
    }

    // Rolling hills: a far, lighter one and a near, richer one, each with a glossy rim.
    Hill(g, H * 0.74f, 70, 0.0024, 0.6, Color.FromArgb(0xA8, 0xE0, 0x6A), Color.FromArgb(0x6D, 0xBF, 0x3E));
    Hill(g, H * 0.82f, 90, 0.0017, 2.1, Color.FromArgb(0x7C, 0xCC, 0x3D), Color.FromArgb(0x2F, 0x8F, 0x22));

    // Bubbles: transparent spheres with a rim and a highlight.
    rng = new Random(5);
    for (var i = 0; i < 34; i++)
    {
        var r = rng.Next(14, 90);
        var x = rng.Next(-40, W);
        var y = rng.Next(40, H - 120);
        using var rim = new Pen(Color.FromArgb(rng.Next(70, 120), 255, 255, 255), Math.Max(1.5f, r / 22f));
        using var fill = new SolidBrush(Color.FromArgb(18, 255, 255, 255));
        g.FillEllipse(fill, x - r, y - r, r * 2, r * 2);
        g.DrawEllipse(rim, x - r, y - r, r * 2, r * 2);
        using var shine = new SolidBrush(Color.FromArgb(110, 255, 255, 255));
        g.FillEllipse(shine, x - r * 0.55f, y - r * 0.62f, r * 0.55f, r * 0.32f);
    }

    return b;
}

static void Hill(Graphics g, float baseY, float amp, double freq, double phase, Color top, Color bottom)
{
    using var path = new GraphicsPath();
    var pts = new List<PointF> { new(0, H) };
    for (var x = 0; x <= W; x += 16)
    {
        pts.Add(new PointF(x, (float)(baseY - amp * Math.Sin(x * freq + phase) - amp * 0.4 * Math.Sin(x * freq * 2.3 + phase * 1.7))));
    }

    pts.Add(new PointF(W, H));
    path.AddLines(pts.ToArray());
    path.CloseFigure();
    using var brush = new LinearGradientBrush(new Rectangle(0, (int)(baseY - amp * 1.5), W, (int)(H - baseY + amp * 1.5) + 1), top, bottom, LinearGradientMode.Vertical);
    g.FillPath(brush, path);
    using var rim = new Pen(Color.FromArgb(120, 255, 255, 255), 3);
    g.DrawLines(rim, pts.Skip(1).Take(pts.Count - 2).ToArray());
}

// ---------------------------------------------------------------- Synthwave: night sky, striped sun, neon grid, ridges
static Bitmap Synthwave()
{
    var b = new Bitmap(W, H);
    using var g = G(b);
    var horizon = H * 0.62f;
    VerticalGradient(g, new Rectangle(0, 0, W, (int)horizon + 1),
        (0f, Color.FromArgb(0x07, 0x03, 0x18)), (0.55f, Color.FromArgb(0x1C, 0x08, 0x3C)), (1f, Color.FromArgb(0x4A, 0x0E, 0x52)));
    VerticalGradient(g, new Rectangle(0, (int)horizon, W, H - (int)horizon),
        (0f, Color.FromArgb(0x1A, 0x05, 0x2A)), (1f, Color.FromArgb(0x06, 0x02, 0x10)));

    var rng = new Random(3);
    for (var i = 0; i < 260; i++)
    {
        var a = rng.Next(40, 200);
        using var s = new SolidBrush(Color.FromArgb(a, 255, 230, 255));
        var size = rng.NextDouble() < 0.1 ? 2.4f : 1.4f;
        g.FillEllipse(s, rng.Next(0, W), rng.Next(0, (int)(horizon * 0.9)), size, size);
    }

    // Striped sun, half below the horizon line.
    var sunR = 300f;
    var cx = W * 0.5f;
    var cy = horizon - 40;
    Glow(g, cx, cy, sunR * 2.1f, Color.FromArgb(70, 255, 60, 170));
    using (var sunPath = new GraphicsPath())
    {
        sunPath.AddEllipse(cx - sunR, cy - sunR, sunR * 2, sunR * 2);
        using var region = new Region(sunPath);
        region.Intersect(new RectangleF(0, 0, W, horizon));
        for (var k = 0; k < 9; k++) // stripes widen toward the bottom
        {
            var y0 = cy - sunR * 0.42f + k * k * 2.2f + k * 9;
            region.Exclude(new RectangleF(0, y0, W, 3 + k * 1.5f));
        }

        using var sunBrush = new LinearGradientBrush(new RectangleF(cx - sunR, cy - sunR, sunR * 2, sunR * 2), Color.FromArgb(0xFF, 0xE0, 0x6B), Color.FromArgb(0xFF, 0x2E, 0x93), LinearGradientMode.Vertical);
        g.FillRegion(sunBrush, region);
    }

    // Ridges in front of the sun.
    Ridge(g, horizon, 120, 0.004, 0.3, Color.FromArgb(0x24, 0x0A, 0x3E));
    Ridge(g, horizon, 70, 0.007, 1.9, Color.FromArgb(0x16, 0x05, 0x2A));

    // Perspective grid.
    using var pink = new Pen(Color.FromArgb(150, 0xFF, 0x2F, 0xC8), 2f);
    using var cyan = new Pen(Color.FromArgb(90, 0x2B, 0xE4, 0xFF), 1.5f);
    for (var i = -26; i <= 26; i++)
    {
        g.DrawLine(i % 2 == 0 ? pink : cyan, cx + i * 22, horizon, cx + i * 260, H);
    }

    for (var j = 1; j < 16; j++)
    {
        var y = horizon + (H - horizon) * MathF.Pow(j / 15f, 1.9f);
        g.DrawLine(pink, 0, y, W, y);
    }

    using var line = new Pen(Color.FromArgb(200, 0xFF, 0x5B, 0xD9), 3f);
    g.DrawLine(line, 0, horizon, W, horizon);

    // A little darker overall, so text over it stays easy to read.
    using var dim = new SolidBrush(Color.FromArgb(70, 4, 0, 14));
    g.FillRectangle(dim, 0, 0, W, H);
    return b;
}

static void Ridge(Graphics g, float horizon, float amp, double freq, double phase, Color color)
{
    using var path = new GraphicsPath();
    var pts = new List<PointF> { new(0, horizon) };
    for (var x = 0; x <= W; x += 12)
    {
        var y = horizon - Math.Abs(amp * Math.Sin(x * freq + phase)) * (0.6 + 0.4 * Math.Sin(x * freq * 3.1 + phase));
        pts.Add(new PointF(x, (float)y));
    }

    pts.Add(new PointF(W, horizon));
    path.AddLines(pts.ToArray());
    path.CloseFigure();
    using var brush = new SolidBrush(color);
    g.FillPath(brush, path);
    using var edge = new Pen(Color.FromArgb(120, 0xFF, 0x4F, 0xD8), 1.6f);
    g.DrawLines(edge, pts.Skip(1).Take(pts.Count - 2).ToArray());
}

// ---------------------------------------------------------------- 90s cyberhacker: phosphor glyph field, grid, vignette
static Bitmap Hacker()
{
    var b = new Bitmap(W, H);
    using var g = G(b);
    g.Clear(Color.FromArgb(0x01, 0x04, 0x02));
    Glow(g, W * 0.55f, H * 0.45f, 1100, Color.FromArgb(60, 0x08, 0x40, 0x1C));

    using var grid = new Pen(Color.FromArgb(22, 0x2F, 0xFF, 0x7A), 1);
    for (var x = 0; x < W; x += 48)
    {
        g.DrawLine(grid, x, 0, x, H);
    }

    for (var y = 0; y < H; y += 48)
    {
        g.DrawLine(grid, 0, y, W, y);
    }

    // Columns of hex, fading down like an old terminal dump.
    var rng = new Random(1990);
    using var font = new Font("Consolas", 15, FontStyle.Regular, GraphicsUnit.Pixel);
    const string glyphs = "0123456789ABCDEF<>/\\|=+-*#:";
    for (var col = 0; col < W / 18; col++)
    {
        if (rng.NextDouble() < 0.55)
        {
            continue;
        }

        var x = col * 18;
        var start = rng.Next(-200, H);
        var length = rng.Next(8, 40);
        for (var i = 0; i < length; i++)
        {
            var y = start + i * 20;
            if (y < 0 || y > H)
            {
                continue;
            }

            var fade = 1.0 - (double)i / length;
            var alpha = (int)(18 + 70 * fade * fade);
            using var brush = new SolidBrush(Color.FromArgb(alpha, 0x3C, 0xFF, 0x86));
            g.DrawString(glyphs[rng.Next(glyphs.Length)].ToString(), font, brush, x, y);
        }
    }

    // Vignette toward the edges.
    using var vignette = new GraphicsPath();
    vignette.AddEllipse(-W * 0.25f, -H * 0.35f, W * 1.5f, H * 1.7f);
    using var vb = new PathGradientBrush(vignette) { CenterColor = Color.FromArgb(0, 0, 0, 0), SurroundColors = [Color.FromArgb(190, 0, 0, 0)] };
    g.FillRectangle(vb, 0, 0, W, H);
    return b;
}

// A 4-pixel-tall tile: one faint dark line, for the CRT scanline overlay.
void SaveScanlines(string path)
{
    using var b = new Bitmap(4, 4, PixelFormat.Format32bppArgb);
    for (var x = 0; x < 4; x++)
    {
        for (var y = 0; y < 4; y++)
        {
            b.SetPixel(x, y, y == 3 ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(0, 0, 0, 0));
        }
    }

    b.Save(path, ImageFormat.Png);
    Console.WriteLine($"scanlines.png: {new FileInfo(path).Length} bytes");
}

// ---------------------------------------------------------------- Y2K kawaii: pastel sky, stars, hearts, sparkles, ribbons
static Bitmap Kawaii()
{
    var b = new Bitmap(W, H);
    using var g = G(b);
    using (var bg = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.White, Color.White, 35f))
    {
        bg.InterpolationColors = new ColorBlend
        {
            Positions = [0f, 0.45f, 1f],
            Colors = [Color.FromArgb(0xFF, 0xD3, 0xE7), Color.FromArgb(0xEC, 0xDD, 0xFF), Color.FromArgb(0xD4, 0xEA, 0xFF)],
        };
        g.FillRectangle(bg, 0, 0, W, H);
    }

    // Faint polka dots.
    for (var y = 20; y < H; y += 64)
    {
        for (var x = (y / 64 % 2) * 32 + 20; x < W; x += 64)
        {
            using var dot = new SolidBrush(Color.FromArgb(34, 255, 255, 255));
            g.FillEllipse(dot, x, y, 10, 10);
        }
    }

    // Soft clouds.
    var rng = new Random(2002);
    for (var i = 0; i < 10; i++)
    {
        var cx = rng.Next(0, W);
        var cy = rng.Next(0, H);
        for (var j = 0; j < 5; j++)
        {
            Glow(g, cx + rng.Next(-120, 120), cy + rng.Next(-40, 40), rng.Next(80, 160), Color.FromArgb(90, 255, 255, 255));
        }
    }

    // Two flowing ribbons.
    Ribbon(g, H * 0.86f, 70, 0.0032, 0.2, Color.FromArgb(70, 0xFF, 0x8E, 0xC4), 46);
    Ribbon(g, H * 0.14f, 60, 0.0027, 2.4, Color.FromArgb(60, 0xB9, 0x9C, 0xFF), 38);

    // Stars, hearts and sparkles, scattered lightly.
    for (var i = 0; i < 70; i++)
    {
        var x = rng.Next(0, W);
        var y = rng.Next(0, H);
        var size = rng.Next(14, 40);
        var kind = rng.Next(3);
        var color = kind switch
        {
            0 => Color.FromArgb(rng.Next(150, 220), 255, 255, 255),
            1 => Color.FromArgb(rng.Next(110, 170), 0xFF, 0x7E, 0xB8),
            _ => Color.FromArgb(rng.Next(90, 170), 255, 255, 255),
        };
        using var brush = new SolidBrush(color);
        switch (kind)
        {
            case 0:
                g.FillPolygon(brush, Star(x, y, size, size * 0.45f, 5));
                break;
            case 1:
                g.FillPath(brush, Heart(x, y, size));
                break;
            default:
                g.FillPolygon(brush, Star(x, y, size * 0.8f, size * 0.16f, 4)); // a four-point sparkle
                break;
        }
    }

    return b;
}

static void Ribbon(Graphics g, float baseY, float amp, double freq, double phase, Color color, float width)
{
    using var path = new GraphicsPath();
    var top = new List<PointF>();
    var bottom = new List<PointF>();
    for (var x = -20; x <= W + 20; x += 14)
    {
        var y = (float)(baseY + amp * Math.Sin(x * freq + phase));
        var w = width * (float)(0.7 + 0.3 * Math.Sin(x * freq * 2 + phase));
        top.Add(new PointF(x, y - w / 2));
        bottom.Add(new PointF(x, y + w / 2));
    }

    bottom.Reverse();
    path.AddLines(top.Concat(bottom).ToArray());
    path.CloseFigure();
    using var brush = new SolidBrush(color);
    g.FillPath(brush, path);
    using var shine = new Pen(Color.FromArgb(90, 255, 255, 255), 2);
    g.DrawLines(shine, top.ToArray());
}

static PointF[] Star(float cx, float cy, float outer, float inner, int points)
{
    var pts = new PointF[points * 2];
    for (var i = 0; i < pts.Length; i++)
    {
        var r = i % 2 == 0 ? outer : inner;
        var a = Math.PI * i / points - Math.PI / 2;
        pts[i] = new PointF(cx + (float)(Math.Cos(a) * r), cy + (float)(Math.Sin(a) * r));
    }

    return pts;
}

static GraphicsPath Heart(float cx, float cy, float s)
{
    var p = new GraphicsPath();
    p.AddBezier(cx, cy + s * 0.35f, cx - s * 1.1f, cy - s * 0.4f, cx - s * 0.4f, cy - s * 1.1f, cx, cy - s * 0.45f);
    p.AddBezier(cx, cy - s * 0.45f, cx + s * 0.4f, cy - s * 1.1f, cx + s * 1.1f, cy - s * 0.4f, cx, cy + s * 0.35f);
    p.CloseFigure();
    return p;
}

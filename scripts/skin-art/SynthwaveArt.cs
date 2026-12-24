using System.Drawing;
using System.Drawing.Drawing2D;
using static SkinArt.Art;

#pragma warning disable CA1416 // Windows-only tool

namespace SkinArt;

/// <summary>
/// 80s Synthwave: a striped neon sun over violet ridges and a pink-and-cyan perspective grid, then blurred, so the
/// skin's glass panels look frosted: the scene stays recognisable while nothing behind text has detail. The blur is
/// in the picture, so it costs nothing while ModIt runs.
/// </summary>
internal static class SynthwaveArt
{
    private const int W = 1920, H = 1200;

    public static void Make(string dir)
    {
        using var b = Draw();
        Blur(b, 7);
        using (var g = G(b))
        {
            using var dim = new SolidBrush(Color.FromArgb(40, 6, 0, 18));
            g.FillRectangle(dim, 0, 0, W, H);
        }

        SaveJpeg(b, dir, "synthwave.jpg", 86);
    }

    private static Bitmap Draw()
        {
        var b = New(W, H);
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

    private static void Ridge(Graphics g, float horizon, float amp, double freq, double phase, Color color)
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

}

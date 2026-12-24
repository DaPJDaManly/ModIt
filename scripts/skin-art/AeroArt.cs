using System.Drawing;
using System.Drawing.Drawing2D;
using static SkinArt.Art;

#pragma warning disable CA1416 // Windows-only tool

namespace SkinArt;

/// <summary>
/// Frutiger Aero: a deep blue sky with sunlit cumulus, aurora streaks and a lens flare over impossibly green rolling
/// hills; glass bubbles that refract what's behind them; tropical fish swimming through the sky and inside floating
/// water orbs.
/// </summary>
internal static class AeroArt
{
    private const int W = 2048, H = 1280;
    private static readonly PointF Sun = new(W * 0.80f, H * 0.13f);

    public static void Make(string dir)
    {
        using var b = New(W, H);
        using (var g = G(b))
        {
            VerticalGradient(g, new RectangleF(0, 0, W, H),
                (0f, Color.FromArgb(0x03, 0x52, 0xD4)), (0.22f, Color.FromArgb(0x0E, 0x78, 0xEA)), (0.45f, Color.FromArgb(0x38, 0xA4, 0xF6)),
                (0.6f, Color.FromArgb(0x92, 0xD2, 0xFB)), (0.7f, Color.FromArgb(0xD8, 0xF2, 0xFF)), (1f, Color.FromArgb(0xE8, 0xF8, 0xFF)));
            Aurora(g);
            SunAndRays(g);
        }

        Clouds(b);
        Hills(b);
        using (var g = G(b))
        {
            GrassBlades(g);
            SkyFish(g);
        }

        var rng = new Random(2007);
        var bubbles = new List<(float X, float Y, float R)>();
        foreach (var (x, y, r) in new[] { (0.62f, 0.22f, 88f), (0.70f, 0.42f, 46f), (0.47f, 0.12f, 34f), (0.93f, 0.40f, 70f), (0.36f, 0.35f, 58f),
                     (0.56f, 0.55f, 40f), (0.24f, 0.18f, 46f), (0.88f, 0.92f, 52f), (0.12f, 0.50f, 64f), (0.74f, 0.08f, 28f) })
        {
            bubbles.Add((x * W, y * H, r));
        }

        for (var i = 0; i < 46; i++)
        {
            var r = (float)(6 + Math.Pow(rng.NextDouble(), 2.2) * 30);
            bubbles.Add(((float)(rng.NextDouble() * W), (float)(rng.NextDouble() * H * 0.85), r));
        }

        Orb(b, W * 0.84f, H * 0.70f, 196, 11);
        Orb(b, W * 0.50f, H * 0.33f, 96, 5);
        foreach (var (x, y, r) in bubbles)
        {
            Refract(b, x, y, r);
        }

        using (var g = G(b))
        {
            foreach (var (x, y, r) in bubbles)
            {
                BubbleGlass(g, x, y, r);
            }

            LensFlare(g);
        }

        SaveJpeg(b, dir, "aero.jpg", 86);
    }

    // ------------------------------------------------------------------ sky light

    private static void Aurora(Graphics g)
    {
        using var layer = New(W, H);
        using (var lg = G(layer))
        {
            void Streak(PointF a, PointF c1, PointF c2, PointF d, Color color, float width)
            {
                using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                lg.DrawBezier(pen, a, c1, c2, d);
            }

            Streak(new(-100, 380), new(500, 120), new(1100, 420), new(2200, 150), Color.FromArgb(70, 0xB8, 0xFF, 0xF2), 120);
            Streak(new(-100, 470), new(600, 260), new(1200, 560), new(2200, 300), Color.FromArgb(55, 0xC6, 0xFF, 0xB0), 70);
            Streak(new(200, 90), new(800, 260), new(1300, 40), new(2200, 220), Color.FromArgb(26, 0xFF, 0xFF, 0xFF), 90);
            Streak(new(-50, 560), new(700, 420), new(1300, 650), new(2150, 470), Color.FromArgb(40, 0x9E, 0xE8, 0xFF), 50);
        }

        Blur(layer, 38);
        g.DrawImageUnscaled(layer, 0, 0);
    }

    private static void SunAndRays(Graphics g)
    {
        Glow(g, Sun.X, Sun.Y, 900, Color.FromArgb(110, 255, 252, 230));
        Glow(g, Sun.X, Sun.Y, 380, Color.FromArgb(170, 255, 255, 240));
        Glow(g, Sun.X, Sun.Y, 120, Color.FromArgb(255, 255, 255, 255), 0.6f);

        using var rays = New(W, H);
        using (var rg = G(rays))
        {
            var rng = new Random(9);
            for (var i = 0; i < 22; i++)
            {
                var a = rng.NextDouble() * Math.PI * 2;
                var len = 500 + rng.NextDouble() * 900;
                var spread = 0.012 + rng.NextDouble() * 0.02;
                var p1 = new PointF(Sun.X + (float)(Math.Cos(a - spread) * len), Sun.Y + (float)(Math.Sin(a - spread) * len));
                var p2 = new PointF(Sun.X + (float)(Math.Cos(a + spread) * len), Sun.Y + (float)(Math.Sin(a + spread) * len));
                using var path = new GraphicsPath();
                path.AddPolygon([Sun, p1, p2]);
                using var brush = new PathGradientBrush(path) { CenterPoint = Sun, CenterColor = Color.FromArgb(70, 255, 255, 245), SurroundColors = [Color.FromArgb(0, 255, 255, 255)] };
                rg.FillPath(brush, path);
            }
        }

        Blur(rays, 5);
        g.DrawImageUnscaled(rays, 0, 0);
    }

    private static void LensFlare(Graphics g)
    {
        var centre = new PointF(W * 0.5f, H * 0.5f);
        var dx = centre.X - Sun.X;
        var dy = centre.Y - Sun.Y;
        foreach (var (t, r, color) in new[]
                 {
                     (0.28f, 34f, Color.FromArgb(46, 0xFF, 0xF4, 0xC0)), (0.46f, 44f, Color.FromArgb(22, 0x9C, 0xFF, 0xD8)),
                     (0.62f, 20f, Color.FromArgb(54, 0xFF, 0xFF, 0xFF)),
                     (1.18f, 46f, Color.FromArgb(30, 0xD8, 0xA8, 0xFF)),
                 })
        {
            var cx = Sun.X + dx * t;
            var cy = Sun.Y + dy * t;
            var hex = Enumerable.Range(0, 6).Select(i => new PointF(cx + r * MathF.Cos(i * MathF.PI / 3 + 0.3f), cy + r * MathF.Sin(i * MathF.PI / 3 + 0.3f))).ToArray();
            using var path = new GraphicsPath();
            path.AddPolygon(hex);
            using var brush = new PathGradientBrush(path) { CenterColor = WithAlpha(color, color.A / 2), SurroundColors = [color] };
            g.FillPath(brush, path);
            using var edge = new Pen(WithAlpha(color, color.A + 20), 1.5f);
            g.DrawPolygon(edge, hex);
        }
    }

    // ------------------------------------------------------------------ clouds (noise density, lit from the sun)

    private sealed record Cloud(float Left, float Right, float Base, float Height, int Seed);

    private static void Clouds(Bitmap b)
    {
        var clouds = new[]
        {
            new Cloud(-60, 640, 520, 250, 1), new Cloud(1120, 1940, 450, 250, 2), new Cloud(660, 1080, 300, 140, 3),
            new Cloud(1700, 2140, 640, 150, 4), new Cloud(300, 620, 690, 90, 5), new Cloud(1320, 1620, 720, 80, 6),
            new Cloud(-80, 260, 230, 120, 7),
        };

        using var px = new Pixels(b);
        foreach (var c in clouds)
        {
            var rng = new Random(c.Seed * 31);
            var blobs = new List<(double X, double Y, double R)>();
            var n = (int)((c.Right - c.Left) / 48);
            for (var i = 0; i < n; i++)
            {
                var t = (i + 0.5) / n;
                var bulge = Math.Sin(t * Math.PI); // taller in the middle
                var r = c.Height * (0.22 + 0.42 * bulge) * (0.7 + rng.NextDouble() * 0.6);
                blobs.Add((c.Left + (c.Right - c.Left) * t + rng.Next(-30, 30), c.Base - r * (0.55 + rng.NextDouble() * 0.35), r));
            }

            double Density(double x, double y)
            {
                double env = 0;
                foreach (var (bx, by, br) in blobs)
                {
                    var d = ((x - bx) * (x - bx) + (y - by) * (y - by)) / (br * br);
                    env = Math.Max(env, 1 - d);
                }

                env *= Smooth(c.Base + 18, c.Base - 40, y); // flat-ish base
                var n1 = Fbm(x / 110.0 + c.Seed * 7, y / 110.0, 6);
                return Math.Clamp(env * 1.7 + n1 * 0.8 - 0.5, 0, 1);
            }

            var toSun = new PointF(Sun.X - (c.Left + c.Right) / 2, Sun.Y - c.Base);
            var len = MathF.Sqrt(toSun.X * toSun.X + toSun.Y * toSun.Y);
            var lx = toSun.X / len * 26;
            var ly = toSun.Y / len * 26;
            var top = (int)Math.Max(0, c.Base - c.Height * 1.5);
            var bottom = (int)Math.Min(H - 1, c.Base + 30);
            Parallel.For(top, bottom, y =>
            {
                for (var x = (int)Math.Max(0, c.Left - 80); x < Math.Min(W, c.Right + 80); x++)
                {
                    var d = Density(x, y);
                    if (d <= 0.001)
                    {
                        continue;
                    }

                    var occ = Density(x + lx, y + ly);
                    var lower = Smooth(c.Base - c.Height * 0.9, c.Base, y);
                    var shade = Math.Clamp(occ * 0.45 + Math.Pow(lower, 2.2) * 0.75, 0, 1);
                    var lit = Color.FromArgb(255, 255, 255, 255);
                    var shadow = Color.FromArgb(255, 0xA6, 0xBE, 0xDE);
                    var col = Mix(lit, shadow, shade);
                    if (occ < 0.15 && d < 0.5)
                    {
                        col = Mix(col, Color.FromArgb(255, 255, 253, 236), 0.6); // silver lining toward the sun
                    }

                    var alpha = Smooth(0, 0.38, d);
                    var under = px[x, y];
                    px[x, y] = Mix(under, col, alpha);
                }
            });
        }
    }

    // ------------------------------------------------------------------ hills, textured grass, blades

    private sealed record Hill(double Base, (double Amp, double Freq, double Phase)[] Waves, Color Top, Color Bottom, double Haze);

    private static double Crest(Hill h, double x) => h.Base - h.Waves.Sum(w => w.Amp * Math.Sin(x * w.Freq + w.Phase));

    private static void Hills(Bitmap b)
    {
        var hills = new[]
        {
            new Hill(800, [(60, 0.0021, 0.4), (25, 0.006, 1.2)], Color.FromArgb(0x7E, 0xCB, 0x5E), Color.FromArgb(0x4E, 0xA8, 0x3A), 0.18),
            new Hill(880, [(80, 0.0016, 2.0), (30, 0.005, 0.2)], Color.FromArgb(0x6C, 0xD4, 0x34), Color.FromArgb(0x35, 0xA0, 0x1C), 0.12),
            new Hill(1000, [(110, 0.0013, 4.1), (35, 0.0042, 1.7)], Color.FromArgb(0x8C, 0xE4, 0x34), Color.FromArgb(0x3C, 0xA6, 0x16), 0.08),
            new Hill(1150, [(90, 0.0019, 0.9), (30, 0.0055, 3.3)], Color.FromArgb(0x9C, 0xEC, 0x3E), Color.FromArgb(0x2F, 0x96, 0x10), 0),
        };

        var haze = Color.FromArgb(0xD8, 0xF2, 0xFF);
        using var px = new Pixels(b);
        foreach (var h in hills)
        {
            Parallel.For(0, W, x =>
            {
                var crest = Crest(h, x);
                var slope = Crest(h, x + 2) - Crest(h, x - 2); // < 0: rising to the right, faces the sun
                var facing = Math.Clamp(-slope * 0.25 + 0.5, 0, 1);
                for (var y = Math.Max(0, (int)crest); y < H; y++)
                {
                    var depth = Math.Max(0, y - crest) / (H - crest + 1);
                    var col = Mix(h.Top, h.Bottom, Math.Pow(depth, 0.7));
                    col = Mix(col, Color.FromArgb(0xD8, 0xFF, 0x7A), (1 - Smooth(0, 0.16, depth)) * (0.25 + 0.45 * facing)); // sunlit crest
                    col = Mix(col, Color.FromArgb(0x1E, 0x6E, 0x0C), (1 - facing) * 0.22 * (1 - h.Haze)); // slopes away from the sun
                    col = Mix(col, Color.FromArgb(0xC8, 0xFF, 0x60), facing * 0.12 * (1 - h.Haze));
                    var texture = Fbm(x / 3.0, y / 9.0, 3) * 0.6 + Fbm(x / 40.0, y / 30.0, 3) * 0.4; // grass grain and patches
                    var k = 1 + texture * (0.22 - h.Haze * 0.2);
                    col = Color.FromArgb(255, (int)Math.Clamp(col.R * k, 0, 255), (int)Math.Clamp(col.G * k, 0, 255), (int)Math.Clamp(col.B * k, 0, 255));
                    col = Mix(col, haze, h.Haze);
                    var edge = Math.Clamp(y - crest + 1, 0, 1); // anti-aliased crest
                    px[x, y] = Mix(px[x, y], col, edge);
                }
            });
        }
    }

    private static void GrassBlades(Graphics g)
    {
        var rng = new Random(77);
        for (var i = 0; i < 9000; i++)
        {
            var x = (float)(rng.NextDouble() * W);
            var edge = Math.Abs(x - W / 2f) / (W / 2f); // taller toward the corners
            var y = (float)(H - rng.NextDouble() * (60 + 120 * edge));
            var height = (float)((28 + rng.NextDouble() * 70) * (0.6 + 0.9 * edge));
            var lean = (float)((rng.NextDouble() - 0.5) * height * 0.8);
            var width = (float)(1.6 + rng.NextDouble() * 2.6);
            var tip = new PointF(x + lean, y - height);
            using var path = new GraphicsPath();
            path.AddBezier(x - width, y, x - width * 0.5f, y - height * 0.5f, x + lean * 0.6f, y - height * 0.8f, tip.X, tip.Y);
            path.AddBezier(tip.X, tip.Y, x + lean * 0.6f + width * 0.3f, y - height * 0.8f, x + width * 0.5f, y - height * 0.5f, x + width, y);
            path.CloseFigure();
            var light = rng.NextDouble();
            var baseCol = Mix(Color.FromArgb(0x23, 0x80, 0x0E), Color.FromArgb(0x3C, 0xA8, 0x18), light);
            var tipCol = Mix(Color.FromArgb(0x7C, 0xDA, 0x2E), Color.FromArgb(0xD4, 0xFF, 0x74), light);
            using var brush = new LinearGradientBrush(new RectangleF(x - 10, tip.Y - 1, 20, height + 2), tipCol, baseCol, LinearGradientMode.Vertical);
            g.FillPath(brush, path);
        }
    }

    // ------------------------------------------------------------------ fish

    private enum Species { Clown, Tang, Angel, Neon }

    private static void SkyFish(Graphics g)
    {
        foreach (var (sp, x, y, size, angle, flip) in new[]
                 {
                     (Species.Clown, 0.66f, 0.30f, 92f, -8f, false), (Species.Angel, 0.75f, 0.18f, 84f, 4f, true), (Species.Tang, 0.58f, 0.44f, 86f, 10f, false),
                     (Species.Clown, 0.93f, 0.26f, 60f, -14f, true), (Species.Neon, 0.40f, 0.24f, 42f, -4f, false), (Species.Neon, 0.43f, 0.27f, 36f, -2f, false),
                     (Species.Neon, 0.385f, 0.285f, 34f, 0f, false), (Species.Angel, 0.28f, 0.42f, 64f, -6f, false),
                 })
        {
            Fish(g, sp, x * W, y * H, size, angle, flip);
            using var trail = new SolidBrush(Color.FromArgb(120, 255, 255, 255));
            var dir = flip ? 1 : -1;
            for (var k = 1; k <= 3; k++)
            {
                var r = size * (0.05f + 0.02f * k);
                g.FillEllipse(trail, x * W + dir * size * (0.55f + k * 0.22f) - r, y * H - size * 0.1f * k - r, r * 2, r * 2);
            }
        }
    }

    /// <summary>A fish facing right (left when flipped), <paramref name="size"/> pixels long.</summary>
    private static void Fish(Graphics g, Species species, float x, float y, float size, float angle, bool flip)
    {
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.RotateTransform(angle);
        g.ScaleTransform(size / 2 * (flip ? -1 : 1), size / 2);
        using var outline = new Pen(Color.FromArgb(200, 0x20, 0x18, 0x18), 0.035f) { LineJoin = LineJoin.Round };

        switch (species)
        {
            case Species.Clown:
            {
                using var tail = new GraphicsPath();
                tail.AddBezier(-0.72f, 0, -0.95f, -0.42f, -1.08f, -0.38f, -1.02f, 0);
                tail.AddBezier(-1.02f, 0, -1.08f, 0.38f, -0.95f, 0.42f, -0.72f, 0);
                Fill(g, tail, Color.FromArgb(0xFF, 0x86, 0x1A), Color.FromArgb(0xF0, 0x5A, 0x00));
                g.DrawPath(outline, tail);
                using var dorsal = new GraphicsPath();
                dorsal.AddBezier(-0.45f, -0.3f, -0.3f, -0.62f, 0.1f, -0.6f, 0.3f, -0.32f);
                Fill(g, dorsal, Color.FromArgb(0xFF, 0x8E, 0x24), Color.FromArgb(0xF2, 0x62, 0x00));
                g.DrawPath(outline, dorsal);
                var body = new GraphicsPath();
                body.AddBezier(0.86f, 0.02f, 0.84f, -0.36f, 0.3f, -0.42f, -0.2f, -0.36f);
                body.AddBezier(-0.2f, -0.36f, -0.55f, -0.32f, -0.72f, -0.12f, -0.74f, 0);
                body.AddBezier(-0.74f, 0, -0.72f, 0.14f, -0.5f, 0.34f, -0.15f, 0.36f);
                body.AddBezier(-0.15f, 0.36f, 0.35f, 0.4f, 0.84f, 0.32f, 0.86f, 0.02f);
                body.CloseFigure();
                Fill(g, body, Color.FromArgb(0xFF, 0x9A, 0x2A), Color.FromArgb(0xF4, 0x5C, 0x00));
                var clip = g.Clip;
                g.SetClip(body, CombineMode.Intersect);
                using var white = new SolidBrush(Color.FromArgb(0xFF, 0xFF, 0xFF));
                using var black = new Pen(Color.FromArgb(0x1A, 0x14, 0x14), 0.06f);
                foreach (var (bx, bw, bend) in new[] { (0.42f, 0.13f, 0.12f), (-0.04f, 0.15f, -0.1f), (-0.6f, 0.1f, 0f) })
                {
                    using var band = new GraphicsPath();
                    band.AddBezier(bx - bw, -0.6f, bx - bw + bend, -0.1f, bx - bw + bend, 0.1f, bx - bw, 0.6f);
                    band.AddLine(bx - bw, 0.6f, bx + bw, 0.6f);
                    band.AddBezier(bx + bw, 0.6f, bx + bw + bend, 0.1f, bx + bw + bend, -0.1f, bx + bw, -0.6f);
                    band.CloseFigure();
                    g.FillPath(white, band);
                    g.DrawPath(black, band);
                }

                Shine(g);
                g.Clip = clip;
                g.DrawPath(outline, body);
                Eye(g, 0.6f, -0.06f, 0.085f);
                body.Dispose();
                break;
            }

            case Species.Tang:
            {
                using var tail = new GraphicsPath();
                tail.AddPolygon([new PointF(-0.7f, 0), new PointF(-1.05f, -0.42f), new PointF(-0.96f, 0), new PointF(-1.05f, 0.42f)]);
                Fill(g, tail, Color.FromArgb(0xFF, 0xE6, 0x2E), Color.FromArgb(0xFF, 0xB8, 0x00));
                g.DrawPath(outline, tail);
                var body = new GraphicsPath();
                body.AddBezier(0.85f, 0.05f, 0.8f, -0.52f, 0.1f, -0.62f, -0.4f, -0.4f);
                body.AddBezier(-0.4f, -0.4f, -0.62f, -0.28f, -0.74f, -0.08f, -0.74f, 0);
                body.AddBezier(-0.74f, 0, -0.74f, 0.12f, -0.6f, 0.36f, -0.3f, 0.46f);
                body.AddBezier(-0.3f, 0.46f, 0.15f, 0.6f, 0.82f, 0.45f, 0.85f, 0.05f);
                body.CloseFigure();
                Fill(g, body, Color.FromArgb(0x3A, 0x78, 0xFF), Color.FromArgb(0x10, 0x34, 0xC8));
                var clip = g.Clip;
                g.SetClip(body, CombineMode.Intersect);
                using var palette = new GraphicsPath();
                palette.AddBezier(0.55f, -0.18f, 0.2f, -0.55f, -0.4f, -0.3f, -0.7f, 0.02f);
                palette.AddBezier(-0.7f, 0.02f, -0.35f, -0.05f, -0.2f, 0.25f, 0.05f, 0.1f);
                palette.AddBezier(0.05f, 0.1f, 0.25f, 0.0f, 0.3f, -0.05f, 0.55f, -0.18f);
                using var dark = new SolidBrush(Color.FromArgb(0x0E, 0x12, 0x2E));
                g.FillPath(dark, palette);
                Shine(g);
                g.Clip = clip;
                g.DrawPath(outline, body);
                using var fin = new GraphicsPath();
                fin.AddBezier(0.2f, 0.12f, 0.05f, 0.28f, -0.1f, 0.3f, -0.12f, 0.2f);
                fin.AddLine(-0.12f, 0.2f, 0.2f, 0.12f);
                Fill(g, fin, Color.FromArgb(0xFF, 0xE8, 0x40), Color.FromArgb(0xFF, 0xBC, 0x00));
                Eye(g, 0.58f, -0.1f, 0.08f);
                body.Dispose();
                break;
            }

            case Species.Angel:
            {
                using var fins = new GraphicsPath();
                fins.AddBezier(0.2f, -0.5f, -0.1f, -0.9f, -0.45f, -1.05f, -0.75f, -1.0f);
                fins.AddBezier(-0.75f, -1.0f, -0.6f, -0.8f, -0.55f, -0.4f, -0.5f, -0.2f);
                fins.AddLine(-0.5f, -0.2f, -0.5f, 0.2f);
                fins.AddBezier(-0.5f, 0.2f, -0.55f, 0.4f, -0.6f, 0.8f, -0.75f, 1.0f);
                fins.AddBezier(-0.75f, 1.0f, -0.45f, 1.05f, -0.1f, 0.9f, 0.2f, 0.5f);
                fins.CloseFigure();
                Fill(g, fins, Color.FromArgb(0xFF, 0xE2, 0x3A), Color.FromArgb(0xFF, 0xA8, 0x10));
                using var finEdge = new Pen(Color.FromArgb(0x1C, 0x6C, 0xF0), 0.05f);
                g.DrawPath(finEdge, fins);
                using var tail = new GraphicsPath();
                tail.AddBezier(-0.55f, 0, -0.8f, -0.35f, -1.0f, -0.32f, -0.98f, 0);
                tail.AddBezier(-0.98f, 0, -1.0f, 0.32f, -0.8f, 0.35f, -0.55f, 0);
                Fill(g, tail, Color.FromArgb(0xFF, 0xE8, 0x48), Color.FromArgb(0xFF, 0xB0, 0x10));
                g.DrawPath(outline, tail);
                var body = new GraphicsPath();
                body.AddBezier(0.8f, 0.02f, 0.7f, -0.62f, -0.1f, -0.75f, -0.55f, -0.12f);
                body.AddLine(-0.55f, -0.12f, -0.55f, 0.12f);
                body.AddBezier(-0.55f, 0.12f, -0.1f, 0.75f, 0.7f, 0.62f, 0.8f, 0.02f);
                body.CloseFigure();
                using (var brush = new LinearGradientBrush(new RectangleF(-0.6f, -0.8f, 1.45f, 1.6f), Color.FromArgb(0x24, 0x8E, 0xFF), Color.FromArgb(0xFF, 0xD8, 0x2E), 0f))
                {
                    g.FillPath(brush, body);
                }

                var clip = g.Clip;
                g.SetClip(body, CombineMode.Intersect);
                using var stripe = new Pen(Color.FromArgb(150, 0xB8, 0xF4, 0xFF), 0.035f);
                for (var sx = -0.4f; sx < 0.7f; sx += 0.16f)
                {
                    g.DrawBezier(stripe, sx, -0.8f, sx + 0.06f, -0.2f, sx + 0.06f, 0.2f, sx, 0.8f);
                }

                Shine(g);
                g.Clip = clip;
                g.DrawPath(outline, body);
                Eye(g, 0.5f, -0.12f, 0.075f);
                body.Dispose();
                break;
            }

            default:
            {
                var body = new GraphicsPath();
                body.AddEllipse(-0.8f, -0.22f, 1.65f, 0.44f);
                Fill(g, body, Color.FromArgb(0xE8, 0xF4, 0xFF), Color.FromArgb(0x9A, 0xB4, 0xC8));
                var clip = g.Clip;
                g.SetClip(body, CombineMode.Intersect);
                using (var cyan = new LinearGradientBrush(new RectangleF(-0.8f, -0.1f, 1.6f, 0.12f), Color.FromArgb(0x00, 0xE8, 0xFF), Color.FromArgb(0x2C, 0x9C, 0xFF), 0f))
                {
                    g.FillRectangle(cyan, -0.8f, -0.1f, 1.6f, 0.1f);
                }

                using var red = new SolidBrush(Color.FromArgb(0xFF, 0x2E, 0x4C));
                g.FillRectangle(red, -0.8f, 0.0f, 0.75f, 0.2f);
                g.Clip = clip;
                using var tail = new GraphicsPath();
                tail.AddPolygon([new PointF(-0.75f, 0), new PointF(-1.05f, -0.22f), new PointF(-1.0f, 0), new PointF(-1.05f, 0.22f)]);
                Fill(g, tail, Color.FromArgb(180, 0xFF, 0x60, 0x70), Color.FromArgb(150, 0xFF, 0x30, 0x40));
                g.DrawPath(outline, body);
                Eye(g, 0.62f, -0.04f, 0.07f);
                body.Dispose();
                break;
            }
        }

        g.Restore(state);
    }

    private static void Fill(Graphics g, GraphicsPath path, Color top, Color bottom)
    {
        var r = path.GetBounds();
        using var brush = new LinearGradientBrush(new RectangleF(r.X, r.Y - 0.01f, r.Width + 0.01f, r.Height + 0.02f), top, bottom, LinearGradientMode.Vertical);
        g.FillPath(brush, path);
    }

    private static void Shine(Graphics g)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(-0.4f, -0.42f, 1.1f, 0.3f);
        using var brush = new PathGradientBrush(path) { CenterColor = Color.FromArgb(150, 255, 255, 255), SurroundColors = [Color.FromArgb(0, 255, 255, 255)] };
        g.FillPath(brush, path);
    }

    private static void Eye(Graphics g, float x, float y, float r)
    {
        using var white = new SolidBrush(Color.FromArgb(0xFF, 0xFA, 0xF0));
        using var black = new SolidBrush(Color.FromArgb(0x10, 0x10, 0x14));
        g.FillEllipse(white, x - r * 1.35f, y - r * 1.35f, r * 2.7f, r * 2.7f);
        g.FillEllipse(black, x - r, y - r, r * 2, r * 2);
        using var hi = new SolidBrush(Color.FromArgb(240, 255, 255, 255));
        g.FillEllipse(hi, x - r * 0.1f, y - r * 0.7f, r * 0.7f, r * 0.7f);
    }

    // ------------------------------------------------------------------ water orbs and bubbles

    /// <summary>A floating sphere of crystal-clear water with fish, caustic light and rising bubbles.</summary>
    private static void Orb(Bitmap b, float cx, float cy, float r, int seed)
    {
        using var water = New((int)(r * 2), (int)(r * 2));
        using (var g = G(water))
        {
            VerticalGradient(g, new RectangleF(0, 0, r * 2, r * 2),
                (0f, Color.FromArgb(0xB8, 0xFA, 0xFF)), (0.35f, Color.FromArgb(0x3C, 0xD4, 0xF2)), (1f, Color.FromArgb(0x06, 0x6E, 0xB4)));
            using (var px = new Pixels(water))
            {
                for (var y = 0; y < px.H; y++)
                {
                    for (var x = 0; x < px.W; x++)
                    {
                        var n = 1 - Math.Abs(Noise((x + seed * 50) / 26.0, y / 26.0)) * 3.2; // caustic network
                        var n2 = 1 - Math.Abs(Noise((x + seed * 90) / 13.0, y / 13.0 + 5)) * 3.6;
                        var c = Math.Clamp(Math.Max(n, n2 * 0.7), 0, 1) * (1 - y / (double)px.H) * 0.55;
                        px[x, y] = Mix(px[x, y], Color.FromArgb(255, 235, 255, 255), c);
                    }
                }
            }

            using var shafts = new LinearGradientBrush(new RectangleF(0, 0, r * 2, r * 2), Color.FromArgb(46, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical);
            for (var k = 0; k < 3; k++)
            {
                g.FillPolygon(shafts, [new PointF(r * (0.5f + 0.3f * k), 0), new PointF(r * (0.62f + 0.3f * k), 0), new PointF(r * (0.3f + 0.42f * k), r * 2), new PointF(r * (0.1f + 0.42f * k), r * 2)]);
            }

            var rng = new Random(seed);
            var kinds = new[] { Species.Clown, Species.Tang, Species.Angel, Species.Clown, Species.Neon, Species.Neon };
            for (var i = 0; i < (r > 150 ? 6 : 2); i++)
            {
                Fish(g, kinds[i], r * (0.45f + (float)rng.NextDouble() * 1.1f), r * (0.55f + (float)rng.NextDouble() * 0.95f), r * (0.34f + (float)rng.NextDouble() * 0.16f), rng.Next(-12, 12), rng.Next(2) == 0);
            }

            using var small = new Pen(Color.FromArgb(170, 255, 255, 255), 1.4f);
            for (var i = 0; i < 18; i++)
            {
                var br = (float)(2 + rng.NextDouble() * 5);
                g.DrawEllipse(small, (float)(r * 0.3 + rng.NextDouble() * r * 1.4), (float)(rng.NextDouble() * r * 1.8), br, br);
            }
        }

        using (var g = G(b))
        {
            using var clip = new GraphicsPath();
            clip.AddEllipse(cx - r, cy - r, r * 2, r * 2);
            g.SetClip(clip);
            g.DrawImageUnscaled(water, (int)(cx - r), (int)(cy - r));
            g.ResetClip();
            BubbleGlass(g, cx, cy, r, orb: true);
        }
    }

    /// <summary>A lens: what's behind a bubble shows inside it, flipped and shrunk, as through real glass.</summary>
    private static void Refract(Bitmap b, float cx, float cy, float r)
    {
        using var px = new Pixels(b);
        var copy = (int[])px.Data.Clone();
        for (var y = (int)(cy - r); y <= cy + r; y++)
        {
            for (var x = (int)(cx - r); x <= cx + r; x++)
            {
                if (x < 0 || y < 0 || x >= W || y >= H)
                {
                    continue;
                }

                var dx = x - cx;
                var dy = y - cy;
                var rho = MathF.Sqrt(dx * dx + dy * dy) / r;
                if (rho > 1)
                {
                    continue;
                }

                var sx = (int)Math.Clamp(cx - dx * 0.6f, 0, W - 1);
                var sy = (int)Math.Clamp(cy - dy * 0.6f, 0, H - 1);
                var behind = Color.FromArgb(copy[sy * W + sx]);
                var col = Mix(px[x, y], behind, 0.55 * (1 - Math.Pow(rho, 6)));
                px[x, y] = Mix(col, Color.FromArgb(255, 240, 252, 255), 0.08);
            }
        }
    }

    private static void BubbleGlass(Graphics g, float cx, float cy, float r, bool orb = false)
    {
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(cx - r, cy - r, r * 2, r * 2);
            using var rim = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(0, 255, 255, 255),
                SurroundColors = [Color.FromArgb(orb ? 120 : 90, 0xDC, 0xF6, 0xFF)],
                FocusScales = new PointF(0.82f, 0.82f),
            };
            g.FillPath(rim, path);
        }

        // Rainbow film along the rim.
        var inset = r * 0.07f;
        for (var k = 0; k < 36; k++)
        {
            using var pen = new Pen(Hsv(k * 10 + cx * 0.3, 0.65, 1, orb ? 50 : 70), Math.Max(1.2f, r * 0.07f));
            g.DrawArc(pen, cx - r + inset, cy - r + inset, (r - inset) * 2, (r - inset) * 2, k * 10, 11);
        }

        using (var edge = new Pen(Color.FromArgb(orb ? 120 : 70, 0x4A, 0x90, 0xC8), Math.Max(1f, r * 0.02f)))
        {
            g.DrawEllipse(edge, cx - r, cy - r, r * 2, r * 2);
        }

        // Window-pane highlight top left, a sparkle, and a soft reflection bottom right.
        var state = g.Save();
        g.TranslateTransform(cx - r * 0.38f, cy - r * 0.5f);
        g.RotateTransform(-32);
        using (var hl = new GraphicsPath())
        {
            hl.AddEllipse(-r * 0.36f, -r * 0.17f, r * 0.72f, r * 0.34f);
            using var brush = new PathGradientBrush(hl) { CenterColor = Color.FromArgb(225, 255, 255, 255), SurroundColors = [Color.FromArgb(0, 255, 255, 255)], FocusScales = new PointF(0.4f, 0.3f) };
            g.FillPath(brush, hl);
        }

        g.Restore(state);
        using (var dot = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
        {
            var d = Math.Max(2f, r * 0.09f);
            g.FillEllipse(dot, cx - r * 0.12f - d / 2, cy - r * 0.7f - d / 2, d, d);
        }

        using var crescent = new Pen(Color.FromArgb(110, 255, 255, 255), Math.Max(1.2f, r * 0.05f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(crescent, cx - r * 0.82f, cy - r * 0.82f, r * 1.64f, r * 1.64f, 18, 58);
    }
}

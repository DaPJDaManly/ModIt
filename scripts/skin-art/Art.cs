using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

#pragma warning disable CA1416 // Windows-only tool

namespace SkinArt;

/// <summary>Shared drawing helpers: smooth graphics, gradients, glows, blur, noise, pixel access, saving.</summary>
internal static class Art
{
    public static Graphics G(Bitmap b)
    {
        var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        return g;
    }

    public static Bitmap New(int w, int h) => new(w, h, PixelFormat.Format32bppArgb);

    public static void SaveJpeg(Bitmap bmp, string dir, string name, long quality = 85)
    {
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        var path = Path.Combine(dir, name);
        using (var opaque = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(opaque))
            {
                g.DrawImageUnscaled(bmp, 0, 0);
            }

            opaque.Save(path, jpeg, p);
        }

        Console.WriteLine($"{name}: {bmp.Width}x{bmp.Height}, {new FileInfo(path).Length / 1024} KB");
    }

    public static void SavePng(Bitmap bmp, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        bmp.Save(path, ImageFormat.Png);
        Console.WriteLine($"{name}: {bmp.Width}x{bmp.Height}, {new FileInfo(path).Length / 1024} KB");
    }

    /// <summary>Draws big (supersampled) and scales down: smoother lines than GDI+ draws at 1x.</summary>
    public static Bitmap Downsample(Bitmap big, int w, int h)
    {
        var small = New(w, h);
        using var g = Graphics.FromImage(small);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(big, new Rectangle(0, 0, w, h), 0, 0, big.Width, big.Height, GraphicsUnit.Pixel);
        return small;
    }

    public static void VerticalGradient(Graphics g, RectangleF r, params (float Pos, Color Color)[] stops)
    {
        using var brush = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), stops[0].Color, stops[^1].Color, LinearGradientMode.Vertical);
        brush.InterpolationColors = new ColorBlend { Positions = stops.Select(s => s.Pos).ToArray(), Colors = stops.Select(s => s.Color).ToArray() };
        g.FillRectangle(brush, r);
    }

    public static void Glow(Graphics g, float cx, float cy, float radius, Color centre, float falloff = 1f)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(cx - radius, cy - radius, radius * 2, radius * 2);
        using var brush = new PathGradientBrush(path) { CenterColor = centre, SurroundColors = [Color.FromArgb(0, centre)] };
        if (falloff != 1f)
        {
            brush.SetSigmaBellShape(1f, falloff);
        }

        g.FillPath(brush, path);
    }

    public static Color Hsv(double h, double s, double v, int a = 255)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, gg, b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromArgb(a, (int)((r + m) * 255), (int)((gg + m) * 255), (int)((b + m) * 255));
    }

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    public static Color WithAlpha(Color c, int a) => Color.FromArgb(Math.Clamp(a, 0, 255), c.R, c.G, c.B);

    public static double Smooth(double e0, double e1, double x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // ------------------------------------------------------------------ pixels

    /// <summary>A bitmap's pixels as BGRA ints, to work on and write back.</summary>
    public sealed class Pixels : IDisposable
    {
        private readonly Bitmap _bmp;
        public readonly int W, H;
        public readonly int[] Data;

        public Pixels(Bitmap bmp)
        {
            _bmp = bmp;
            W = bmp.Width;
            H = bmp.Height;
            Data = new int[W * H];
            var d = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(d.Scan0, Data, 0, Data.Length);
            bmp.UnlockBits(d);
        }

        public Color this[int x, int y]
        {
            get => Color.FromArgb(Data[Math.Clamp(y, 0, H - 1) * W + Math.Clamp(x, 0, W - 1)]);
            set => Data[y * W + x] = value.ToArgb();
        }

        public void Dispose()
        {
            var d = _bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(Data, 0, d.Scan0, Data.Length);
            _bmp.UnlockBits(d);
        }
    }

    /// <summary>A near-Gaussian blur (three box passes each way), alpha included.</summary>
    public static void Blur(Bitmap bmp, int radius)
    {
        using var px = new Pixels(bmp);
        var w = px.W;
        var h = px.H;
        var ch = new float[4][];
        for (var c = 0; c < 4; c++)
        {
            ch[c] = new float[w * h];
        }

        for (var i = 0; i < w * h; i++)
        {
            var v = px.Data[i];
            ch[0][i] = (v >> 24) & 255;
            ch[1][i] = (v >> 16) & 255;
            ch[2][i] = (v >> 8) & 255;
            ch[3][i] = v & 255;
        }

        // Premultiply so transparent pixels don't bleed black.
        for (var i = 0; i < w * h; i++)
        {
            var a = ch[0][i] / 255f;
            ch[1][i] *= a;
            ch[2][i] *= a;
            ch[3][i] *= a;
        }

        var tmp = new float[w * h];
        Parallel.For(0, 4, c =>
        {
            var buf = new float[w * h];
            for (var pass = 0; pass < 3; pass++)
            {
                BoxH(ch[c], buf, w, h, radius);
                BoxV(buf, ch[c], w, h, radius);
            }
        });

        for (var i = 0; i < w * h; i++)
        {
            var a = Math.Clamp(ch[0][i], 0, 255);
            var k = a > 0.01f ? 255f / a : 0;
            int C(float v) => (int)Math.Clamp(v * k, 0, 255);
            px.Data[i] = ((int)a << 24) | (C(ch[1][i]) << 16) | (C(ch[2][i]) << 8) | C(ch[3][i]);
        }
    }

    private static void BoxH(float[] src, float[] dst, int w, int h, int r)
    {
        var norm = 1f / (2 * r + 1);
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            float acc = 0;
            for (var x = -r; x <= r; x++)
            {
                acc += src[row + Math.Clamp(x, 0, w - 1)];
            }

            for (var x = 0; x < w; x++)
            {
                dst[row + x] = acc * norm;
                acc += src[row + Math.Min(x + r + 1, w - 1)] - src[row + Math.Max(x - r, 0)];
            }
        }
    }

    private static void BoxV(float[] src, float[] dst, int w, int h, int r)
    {
        var norm = 1f / (2 * r + 1);
        for (var x = 0; x < w; x++)
        {
            float acc = 0;
            for (var y = -r; y <= r; y++)
            {
                acc += src[Math.Clamp(y, 0, h - 1) * w + x];
            }

            for (var y = 0; y < h; y++)
            {
                dst[y * w + x] = acc * norm;
                acc += src[Math.Min(y + r + 1, h - 1) * w + x] - src[Math.Max(y - r, 0) * w + x];
            }
        }
    }

    // ------------------------------------------------------------------ noise

    private static readonly int[] Perm = MakePerm();

    private static int[] MakePerm()
    {
        var rng = new Random(20050101);
        var p = Enumerable.Range(0, 256).OrderBy(_ => rng.Next()).ToArray();
        return [.. p, .. p];
    }

    private static double Grad(int hash, double x, double y) => (hash & 7) switch
    {
        0 => x + y, 1 => -x + y, 2 => x - y, 3 => -x - y, 4 => x, 5 => -x, 6 => y, _ => -y,
    };

    /// <summary>Perlin noise in about -1..1.</summary>
    public static double Noise(double x, double y)
    {
        var xi = (int)Math.Floor(x) & 255;
        var yi = (int)Math.Floor(y) & 255;
        var xf = x - Math.Floor(x);
        var yf = y - Math.Floor(y);
        var u = xf * xf * xf * (xf * (xf * 6 - 15) + 10);
        var v = yf * yf * yf * (yf * (yf * 6 - 15) + 10);
        var aa = Perm[Perm[xi] + yi];
        var ab = Perm[Perm[xi] + yi + 1];
        var ba = Perm[Perm[xi + 1] + yi];
        var bb = Perm[Perm[xi + 1] + yi + 1];
        var x1 = Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1, yf), u);
        var x2 = Lerp(Grad(ab, xf, yf - 1), Grad(bb, xf - 1, yf - 1), u);
        return Lerp(x1, x2, v);
    }

    public static double Fbm(double x, double y, int octaves = 5, double gain = 0.5)
    {
        double sum = 0, amp = 1, norm = 0;
        for (var i = 0; i < octaves; i++)
        {
            sum += Noise(x, y) * amp;
            norm += amp;
            amp *= gain;
            x *= 2.03;
            y *= 2.03;
        }

        return sum / norm;
    }

    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    // ------------------------------------------------------------------ shapes

    public static PointF[] Star(float cx, float cy, float outer, float inner, int points, float rotation = 0)
    {
        var pts = new PointF[points * 2];
        for (var i = 0; i < pts.Length; i++)
        {
            var r = i % 2 == 0 ? outer : inner;
            var a = Math.PI * i / points - Math.PI / 2 + rotation;
            pts[i] = new PointF(cx + (float)(Math.Cos(a) * r), cy + (float)(Math.Sin(a) * r));
        }

        return pts;
    }

    public static GraphicsPath Heart(float cx, float cy, float s)
    {
        var p = new GraphicsPath();
        p.AddBezier(cx, cy + s * 0.8f, cx - s * 1.25f, cy - s * 0.05f, cx - s * 0.65f, cy - s * 0.95f, cx, cy - s * 0.35f);
        p.AddBezier(cx, cy - s * 0.35f, cx + s * 0.65f, cy - s * 0.95f, cx + s * 1.25f, cy - s * 0.05f, cx, cy + s * 0.8f);
        p.CloseFigure();
        return p;
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // A 4-pixel-tall tile: one faint dark line, for the CRT scanline overlay.
    public static void SaveScanlines(string dir)
    {
        using var b = New(4, 4);
        for (var x = 0; x < 4; x++)
        {
            for (var y = 0; y < 4; y++)
            {
                b.SetPixel(x, y, y == 3 ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(0, 0, 0, 0));
            }
        }

        SavePng(b, dir, "scanlines.png");
    }
}

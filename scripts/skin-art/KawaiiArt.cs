using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using static SkinArt.Art;

#pragma warning disable CA1416 // Windows-only tool

namespace SkinArt;

/// <summary>
/// 2000s kawaii doodle art: a stationery world of small original chibi girls (many outfits, hairstyles, poses and
/// faces), little animals and cute things, drawn with fine slightly wobbly ink lines and soft pastel fills. Three
/// pieces: a seamless notebook-paper tile for the background, a vignette for the sidebar, and a scene for the corner
/// of the page. Every character is original; none is based on an existing one.
/// </summary>
internal static class KawaiiArt
{
    private const float SS = 2; // drawn at 2x, scaled down for smooth ink

    public static void Make(string dir)
    {
        using (var tile = Paper())
        {
            SavePng(tile, dir, "kawaii-paper.png");
        }

        using (var rail = Rail())
        {
            SavePng(rail, dir, "kawaii-rail.png");
        }

        using (var corner = Corner())
        {
            SavePng(corner, dir, "kawaii-corner.png");
        }
    }

    // ------------------------------------------------------------------ the three pieces

    private const int Tile = 640;

    private static Bitmap Paper()
    {
        var size = (int)(Tile * SS);
        using var big = New(size, size);
        using (var g = G(big))
        {
            g.Clear(Color.FromArgb(0xFF, 0xF4, 0xF8));
            using var grid = new Pen(Color.FromArgb(0xF7, 0xDE, 0xEA), 1.6f);
            for (var i = 0; i < size; i += (int)(32 * SS))
            {
                g.DrawLine(grid, i, 0, i, size);
                g.DrawLine(grid, 0, i, size, i);
            }

            using var dots = new SolidBrush(Color.FromArgb(0xFA, 0xD4, 0xE4));
            for (var x = 16 * SS; x < size; x += 64 * SS)
            {
                for (var y = 16 * SS; y < size; y += 64 * SS)
                {
                    g.FillEllipse(dots, x - 3, y - 3, 6, 6);
                }
            }
        }

        // The doodles go on a layer of their own, printed softly onto the paper, and wrap at the edges.
        using var layer = New(size, size);
        using (var g = G(layer))
        {
            var rng = new Random(2003);
            var items = new List<(float X, float Y, Action<Doodle> Draw)>
            {
                (90, 110, d => d.Girl(new(Hair.Twin, HairPink, Outfit.Sailor, Pose.Peace, Face.Happy, Extra.Bow, EyeBlue), 15)),
                (420, 330, d => d.Girl(new(Hair.Bob, HairBrown, Outfit.CatHoodie, Pose.Wave, Face.Smile, Extra.None, EyePurple), 15)),
                (200, 520, d => d.Girl(new(Hair.Buns, HairLavender, Outfit.Pajamas, Pose.Sleep, Face.Sleepy, Extra.None, EyeBrown), 14)),
                (560, 80, d => d.Girl(new(Hair.Long, HairBlonde, Outfit.Dress, Pose.Hug, Face.Smile, Extra.Clip, EyeBlue), 14)),
                (300, 120, d => d.Kitten(13, Color.FromArgb(0xFF, 0xFF, 0xFF))),
                (560, 520, d => d.Shiba(13)),
                (40, 360, d => d.Bunny(12)),
                (330, 620, d => d.Hamster(12)),
                (470, 190, d => d.Puppy(12)),
                (220, 270, d => d.Heart(9, PinkHeart)), (600, 300, d => d.Star(9, Butter)), (130, 260, d => d.Sparkle(7)),
                (380, 470, d => d.Flower(9, BabyBlue)), (520, 420, d => d.Note(9)), (60, 590, d => d.Candy(9)),
                (260, 380, d => d.Bow(10, Lavender)), (480, 600, d => d.Cloud(12)), (150, 430, d => d.Strawberry(8)),
                (620, 620, d => d.Heart(7, Peach)), (360, 230, d => d.Sparkle(6)), (20, 200, d => d.Star(7, Pink)),
                (440, 70, d => d.Handbag(9)), (100, 470, d => d.Lipstick(8)), (300, 460, d => d.Shoe(8)),
                (170, 330, d => d.Sparkle(6)), (520, 150, d => d.Flower(8, Pink)), (60, 40, d => d.Note(8)), (610, 450, d => d.Candy(8)),
                (350, 380, d => d.Heart(7, Lavender)), (230, 600, d => d.Star(7, BabyBlue)), (470, 480, d => d.Cloud(10)), (20, 520, d => d.Bow(8, Pink)),
                (540, 230, d => d.Text("nya~", 15, Pink)), (240, 40, d => d.Text("かわいい", 13, Lavender)), (400, 560, d => d.Text("♡", 18, PinkHeart)),
            };

            foreach (var (x, y, draw) in items)
            {
                foreach (var ox in new[] { -Tile, 0, Tile })
                {
                    foreach (var oy in new[] { -Tile, 0, Tile })
                    {
                        var d = new Doodle(g, (x + ox) * SS, (y + oy) * SS, new Random((int)(x * 7 + y)));
                        draw(d);
                    }
                }
            }
        }

        using (var g = G(big))
        {
            using var attrs = new System.Drawing.Imaging.ImageAttributes();
            attrs.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.45f });
            g.DrawImage(layer, new Rectangle(0, 0, size, size), 0, 0, size, size, GraphicsUnit.Pixel, attrs);
        }

        return Downsample(big, Tile, Tile);
    }

    private static Bitmap Rail()
    {
        const int w = 216, h = 280;
        using var big = New((int)(w * SS), (int)(h * SS));
        using (var g = G(big))
        {
            void At(float x, float y, Action<Doodle> draw) => draw(new Doodle(g, x * SS, y * SS, new Random((int)(x + y * 3))));
            At(120, 140, d => d.Girl(new(Hair.Long, HairPink, Outfit.Sweater, Pose.Hug, Face.Happy, Extra.Bow, EyePurple), 30));
            At(42, 220, d => d.Kitten(17, Color.FromArgb(0xFF, 0xD9, 0xB0)));
            At(184, 230, d => d.Bunny(14));
            At(36, 70, d => d.Heart(11, PinkHeart));
            At(190, 60, d => d.Sparkle(9));
            At(30, 140, d => d.Star(8, Butter));
            At(196, 150, d => d.Note(9));
            At(108, 262, d => d.Text("daisuki ♡", 17, Pink));
        }

        return Downsample(big, w, h);
    }

    private static Bitmap Corner()
    {
        const int w = 560, h = 330;
        using var big = New((int)(w * SS), (int)(h * SS));
        using (var g = G(big))
        {
            void At(float x, float y, Action<Doodle> draw) => draw(new Doodle(g, x * SS, y * SS, new Random((int)(x * 5 + y))));
            At(318, 246, d => d.Text("☆ kira kira ☆", 18, Lavender));
            At(110, 150, d => d.Girl(new(Hair.Pony, HairBrown, Outfit.Fashion, Pose.Peace, Face.Wink, Extra.None, EyeBrown), 30));
            At(245, 140, d => d.Girl(new(Hair.Twin, HairLavender, Outfit.Magical, Pose.Jump, Face.Goofy, Extra.Bow, EyeBlue), 30));
            At(385, 150, d => d.Girl(new(Hair.Bob, HairNavy, Outfit.CatHoodie, Pose.Wave, Face.Smile, Extra.None, EyePurple), 30));
            At(500, 165, d => d.Girl(new(Hair.Buns, HairMint, Outfit.Winter, Pose.Stand, Face.Surprised, Extra.Earmuffs, EyeBrown), 26));
            At(190, 290, d => d.Shiba(20));
            At(310, 295, d => d.Hamster(16));
            At(440, 290, d => d.Puppy(18));
            At(530, 290, d => d.Kitten(16, Color.FromArgb(0xC8, 0xC8, 0xD2)));
            At(40, 290, d => d.Bunny(17));
            At(30, 60, d => d.Flower(12, Pink));
            At(170, 40, d => d.Note(12));
            At(320, 30, d => d.Heart(12, PinkHeart));
            At(455, 40, d => d.Sparkle(11));
            At(540, 70, d => d.Star(11, Butter));
            At(20, 140, d => d.Candy(11));
            At(545, 230, d => d.Handbag(12));
            At(250, 30, d => d.Cloud(16));
            At(120, 300, d => d.Flower(10, BabyBlue));
        }

        return Downsample(big, w, h);
    }

    // ------------------------------------------------------------------ palette

    private static readonly Color InkColor = Color.FromArgb(0x5E, 0x3C, 0x50);
    private static readonly Color SkinC = Color.FromArgb(0xFF, 0xEA, 0xDE);
    private static readonly Color SkinShade = Color.FromArgb(0xFB, 0xD2, 0xC4);
    private static readonly Color Pink = Color.FromArgb(0xFF, 0xA8, 0xC8);
    private static readonly Color PinkHeart = Color.FromArgb(0xFF, 0x7E, 0xAE);
    private static readonly Color BabyBlue = Color.FromArgb(0xA9, 0xD8, 0xFF);
    private static readonly Color Lavender = Color.FromArgb(0xC9, 0xB4, 0xF4);
    private static readonly Color Cream = Color.FromArgb(0xFF, 0xF6, 0xE4);
    private static readonly Color Peach = Color.FromArgb(0xFF, 0xC9, 0xAE);
    private static readonly Color Butter = Color.FromArgb(0xFF, 0xE6, 0x8E);
    private static readonly Color Mint = Color.FromArgb(0xB4, 0xEC, 0xD4);
    private static readonly Color White = Color.FromArgb(0xFF, 0xFF, 0xFF);

    private static readonly Color HairPink = Color.FromArgb(0xFF, 0xB6, 0xD2);
    private static readonly Color HairBrown = Color.FromArgb(0xB8, 0x82, 0x66);
    private static readonly Color HairNavy = Color.FromArgb(0x5C, 0x58, 0x86);
    private static readonly Color HairBlonde = Color.FromArgb(0xFF, 0xE2, 0x92);
    private static readonly Color HairLavender = Color.FromArgb(0xC6, 0xB2, 0xF2);
    private static readonly Color HairMint = Color.FromArgb(0x9C, 0xE0, 0xC8);

    private static readonly Color EyeBlue = Color.FromArgb(0x3C, 0x6E, 0xC8);
    private static readonly Color EyePurple = Color.FromArgb(0x7A, 0x4C, 0xB4);
    private static readonly Color EyeBrown = Color.FromArgb(0x8A, 0x55, 0x36);

    internal enum Hair { Long, Twin, Bob, Buns, Pony }
    internal enum Outfit { Sweater, Dress, CatHoodie, Sailor, Pajamas, Magical, Winter, Fashion }
    internal enum Pose { Stand, Wave, Peace, Hug, Jump, Sleep }
    internal enum Face { Smile, Happy, Wink, Goofy, Sleepy, Surprised }
    internal enum Extra { None, Bow, Clip, Earmuffs }
    internal sealed record GirlSpec(Hair Hair, Color HairColor, Outfit Outfit, Pose Pose, Face Face, Extra Extra, Color Eyes);

    // ------------------------------------------------------------------ drawing in a doodle's own units

    /// <summary>One doodle at a place: the transform maps its units (a head's radius, or an item's size) to pixels.</summary>
    internal sealed class Doodle
    {
        private readonly Graphics _g;
        private readonly float _x, _y;
        private readonly Random _rng;
        private float _unit = 1;
        private int _seed;

        public Doodle(Graphics g, float x, float y, Random rng)
        {
            _g = g;
            _x = x;
            _y = y;
            _rng = rng;
            _seed = rng.Next(1000);
        }

        private GraphicsState Begin(float unitPx, float rotate = 0)
        {
            var s = _g.Save();
            _unit = unitPx * SS;
            _g.TranslateTransform(_x, _y);
            _g.RotateTransform(rotate);
            _g.ScaleTransform(_unit, _unit);
            return s;
        }

        private void End(GraphicsState s) => _g.Restore(s);

        /// <summary>Ink: a fine, slightly wobbly outline, the same width at any size.</summary>
        private void Ink(GraphicsPath path, float weight = 1)
        {
            using var flat = (GraphicsPath)path.Clone();
            flat.Flatten(new Matrix(), 0.015f);
            var pts = flat.PathPoints;
            var types = flat.PathTypes;
            if (pts.Length < 2)
            {
                return;
            }

            var amp = 0.6f / _unit * SS;
            var wobble = new PointF[pts.Length];
            for (var i = 0; i < pts.Length; i++)
            {
                var n = (float)Noise(i * 0.35 + _seed, _seed * 0.1);
                var m = (float)Noise(i * 0.35 + _seed + 50, _seed * 0.1);
                wobble[i] = new PointF(pts[i].X + n * amp, pts[i].Y + m * amp);
            }

            using var w = new GraphicsPath(wobble, types);
            using var pen = new Pen(InkColor, 1.15f * weight * SS / _unit) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            _g.DrawPath(pen, w);
            _seed++;
        }

        private void Shape(GraphicsPath path, Color fill, float weight = 1)
        {
            using var brush = new SolidBrush(fill);
            _g.FillPath(brush, path);
            Ink(path, weight);
        }

        private void Ellipse(float cx, float cy, float rx, float ry, Color fill, float weight = 1)
        {
            using var p = new GraphicsPath();
            p.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
            Shape(p, fill, weight);
        }

        private void Line(float weight, params PointF[] pts)
        {
            using var p = new GraphicsPath();
            if (pts.Length == 4)
            {
                p.AddBezier(pts[0], pts[1], pts[2], pts[3]);
            }
            else
            {
                p.AddLines(pts);
            }

            Ink(p, weight);
        }

        private void Arc(float cx, float cy, float rx, float ry, float start, float sweep, float weight = 1)
        {
            using var p = new GraphicsPath();
            p.AddArc(cx - rx, cy - ry, rx * 2, ry * 2, start, sweep);
            Ink(p, weight);
        }

        private void Soft(float cx, float cy, float rx, float ry, Color c)
        {
            using var brush = new SolidBrush(c);
            _g.FillEllipse(brush, cx - rx, cy - ry, rx * 2, ry * 2);
        }

        private static GraphicsPath Capsule(PointF a, PointF b, float r)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len = MathF.Sqrt(dx * dx + dy * dy);
            var angle = MathF.Atan2(dy, dx) * 180 / MathF.PI;
            var p = new GraphicsPath();
            p.AddArc(-r, -r, r * 2, r * 2, 90, 180);
            p.AddArc(len - r, -r, r * 2, r * 2, 270, 180);
            p.CloseFigure();
            using var m = new Matrix();
            m.Translate(a.X, a.Y);
            m.Rotate(angle);
            p.Transform(m);
            return p;
        }

        private static GraphicsPath Poly(params float[] xy)
        {
            var p = new GraphicsPath();
            var pts = new PointF[xy.Length / 2];
            for (var i = 0; i < pts.Length; i++)
            {
                pts[i] = new PointF(xy[i * 2], xy[i * 2 + 1]);
            }

            p.AddClosedCurve(pts, 0.35f);
            return p;
        }

        // ============================================================== chibi girls (head radius = 1)

        public void Girl(GirlSpec s, float headPx)
        {
            var state = Begin(headPx, s.Pose == Pose.Jump ? -6 : 0);
            var lift = s.Pose == Pose.Jump ? -0.35f : 0;
            _g.TranslateTransform(0, lift);
            var sitting = s.Pose is Pose.Sleep or Pose.Hug;

            HairBack(s);
            if (s.Outfit == Outfit.CatHoodie)
            {
                Hood(Pink);
            }

            Legs(s, sitting);
            Body(s);
            Arms(s);
            Head(s);
            HairFront(s);
            Accessory(s);
            if (s.Pose == Pose.Jump)
            {
                Line(0.8f, new(-0.7f, 2.75f), new(-0.4f, 2.75f));
                Line(0.8f, new(0.35f, 2.85f), new(0.75f, 2.85f));
                Line(0.8f, new(-0.2f, 3.0f), new(0.2f, 3.0f));
            }

            if (s.Pose == Pose.Sleep)
            {
                Zzz(1.15f, -1.0f);
            }

            End(state);
        }

        private void HairBack(GirlSpec s)
        {
            var c = s.HairColor;
            switch (s.Hair)
            {
                case Hair.Long:
                    Shape(Poly(-1.05f, -0.4f, -1.18f, 0.6f, -1.1f, 1.7f, -0.4f, 1.85f, 0.4f, 1.85f, 1.1f, 1.7f, 1.18f, 0.6f, 1.05f, -0.4f, 0f, -1.1f), c);
                    break;
                case Hair.Twin:
                    foreach (var side in new[] { -1f, 1f })
                    {
                        Shape(Poly(side * 0.9f, -0.5f, side * 1.55f, 0.1f, side * 1.6f, 1.0f, side * 1.3f, 1.75f, side * 1.15f, 1.1f, side * 1.0f, 0.3f), c);
                        Ellipse(side * 1.0f, -0.42f, 0.13f, 0.13f, PinkHeart);
                    }

                    Shape(Poly(-1.06f, -0.2f, -1.05f, 0.55f, 1.05f, 0.55f, 1.06f, -0.2f, 0f, -1.1f), c);
                    break;
                case Hair.Bob:
                    Shape(Poly(-1.12f, -0.3f, -1.2f, 0.55f, -0.9f, 0.85f, 0.9f, 0.85f, 1.2f, 0.55f, 1.12f, -0.3f, 0f, -1.12f), c);
                    break;
                case Hair.Buns:
                    Ellipse(-0.72f, -0.9f, 0.4f, 0.38f, c);
                    Ellipse(0.72f, -0.9f, 0.4f, 0.38f, c);
                    Shape(Poly(-1.08f, -0.25f, -1.12f, 0.6f, 1.12f, 0.6f, 1.08f, -0.25f, 0f, -1.1f), c);
                    break;
                case Hair.Pony:
                    Shape(Poly(0.6f, -0.9f, 1.35f, -0.6f, 1.65f, 0.3f, 1.45f, 1.25f, 1.25f, 0.5f, 0.95f, -0.2f), c);
                    Shape(Poly(-1.06f, -0.2f, -1.08f, 0.5f, 1.08f, 0.5f, 1.06f, -0.2f, 0f, -1.1f), c);
                    Ellipse(0.82f, -0.78f, 0.12f, 0.12f, Butter);
                    break;
            }
        }

        private void Hood(Color c)
        {
            Shape(Poly(-1.3f, 0.5f, -1.35f, -0.4f, -0.95f, -1.15f, 0f, -1.35f, 0.95f, -1.15f, 1.35f, -0.4f, 1.3f, 0.5f, 0.9f, 0.95f, -0.9f, 0.95f), c);
            foreach (var side in new[] { -1f, 1f })
            {
                using var ear = new GraphicsPath();
                ear.AddPolygon([new PointF(side * 0.55f, -1.2f), new PointF(side * 1.1f, -1.75f), new PointF(side * 1.15f, -0.85f)]);
                Shape(ear, c);
                using var inner = new GraphicsPath();
                inner.AddPolygon([new PointF(side * 0.75f, -1.15f), new PointF(side * 1.04f, -1.5f), new PointF(side * 1.06f, -1.0f)]);
                using var b = new SolidBrush(White);
                _g.FillPath(b, inner);
            }
        }

        private void Legs(GirlSpec s, bool sitting)
        {
            var shoe = s.Outfit switch
            {
                Outfit.Pajamas => Pink, Outfit.Winter => Color.FromArgb(0xC8, 0x9A, 0x7E), Outfit.Magical => White,
                Outfit.Sailor => Color.FromArgb(0x6A, 0x4E, 0x5E), _ => Color.FromArgb(0xE8, 0x7E, 0xA8),
            };
            var legColor = s.Outfit switch { Outfit.Pajamas => Lavender, Outfit.Winter => Color.FromArgb(0x9E, 0xA8, 0xD8), Outfit.Sailor => White, _ => SkinC };
            if (sitting)
            {
                foreach (var side in new[] { -1f, 1f })
                {
                    using var leg = Capsule(new PointF(side * 0.28f, 1.75f), new PointF(side * 0.78f, 2.05f), 0.17f);
                    Shape(leg, legColor);
                    Ellipse(side * 0.86f, 2.07f, 0.2f, 0.15f, shoe);
                }

                return;
            }

            var bend = s.Pose == Pose.Jump;
            foreach (var side in new[] { -1f, 1f })
            {
                var foot = bend && side > 0 ? new PointF(0.55f, 2.1f) : new PointF(side * 0.3f, 2.38f);
                using var leg = Capsule(new PointF(side * 0.26f, 1.7f), foot, 0.15f);
                Shape(leg, legColor);
                Ellipse(foot.X + side * 0.05f, foot.Y + 0.08f, 0.21f, 0.13f, shoe);
            }
        }

        private void Body(GirlSpec s)
        {
            switch (s.Outfit)
            {
                case Outfit.Sweater:
                    Shape(Poly(-0.55f, 0.85f, -0.85f, 1.45f, -0.8f, 1.85f, 0f, 1.92f, 0.8f, 1.85f, 0.85f, 1.45f, 0.55f, 0.85f), Pink);
                    for (var x = -0.5f; x <= 0.5f; x += 0.25f)
                    {
                        Line(0.6f, new(x, 1.25f), new(x, 1.75f));
                    }

                    Ellipse(0, 0.9f, 0.4f, 0.14f, Color.FromArgb(0xFF, 0x96, 0xBC));
                    break;
                case Outfit.Dress:
                    Shape(Poly(-0.42f, 0.86f, -0.45f, 1.25f, -0.95f, 1.85f, 0f, 1.92f, 0.95f, 1.85f, 0.45f, 1.25f, 0.42f, 0.86f), BabyBlue);
                    for (var x = -0.8f; x <= 0.81f; x += 0.32f)
                    {
                        Ellipse(x, 1.88f, 0.17f, 0.09f, White, 0.7f);
                    }

                    Ellipse(0, 1.25f, 0.5f, 0.07f, Pink, 0.7f);
                    Bowtie(0, 1.25f, 0.18f, PinkHeart);
                    break;
                case Outfit.CatHoodie:
                    Shape(Poly(-0.55f, 0.85f, -0.72f, 1.5f, -0.68f, 1.8f, 0.68f, 1.8f, 0.72f, 1.5f, 0.55f, 0.85f), Pink);
                    using (var pocket = new GraphicsPath())
                    {
                        pocket.AddArc(-0.32f, 1.38f, 0.64f, 0.5f, 180, 180);
                        pocket.CloseFigure();
                        Shape(pocket, Color.FromArgb(0xFF, 0x96, 0xBC), 0.7f);
                    }

                    Line(0.6f, new(-0.15f, 0.95f), new(-0.17f, 1.2f));
                    Line(0.6f, new(0.15f, 0.95f), new(0.17f, 1.2f));
                    Ellipse(0, 1.95f, 0.62f, 0.12f, Color.FromArgb(0x8E, 0x8E, 0xB8), 0.7f); // shorts
                    break;
                case Outfit.Sailor:
                    Shape(Poly(-0.75f, 1.35f, -0.85f, 1.82f, 0f, 1.9f, 0.85f, 1.82f, 0.75f, 1.35f), Color.FromArgb(0x6E, 0x78, 0xB8));
                    for (var x = -0.5f; x <= 0.5f; x += 0.25f)
                    {
                        Line(0.6f, new(x * 0.9f, 1.4f), new(x * 1.1f, 1.84f));
                    }

                    Shape(Poly(-0.48f, 0.86f, -0.6f, 1.38f, 0.6f, 1.38f, 0.48f, 0.86f), White);
                    using (var collar = new GraphicsPath())
                    {
                        collar.AddPolygon([new PointF(-0.5f, 0.88f), new PointF(0, 1.25f), new PointF(0.5f, 0.88f), new PointF(0.3f, 0.86f), new PointF(0, 1.05f), new PointF(-0.3f, 0.86f)]);
                        Shape(collar, Color.FromArgb(0x6E, 0x78, 0xB8), 0.7f);
                    }

                    Bowtie(0, 1.15f, 0.2f, Color.FromArgb(0xFF, 0x6E, 0x8C));
                    break;
                case Outfit.Pajamas:
                    Shape(Poly(-0.52f, 0.86f, -0.7f, 1.5f, -0.68f, 1.8f, 0.68f, 1.8f, 0.7f, 1.5f, 0.52f, 0.86f), Lavender);
                    using (var dots = new SolidBrush(White))
                    {
                        foreach (var (dx, dy) in new[] { (-0.4f, 1.1f), (0.3f, 1.2f), (-0.2f, 1.55f), (0.45f, 1.6f), (0f, 1.35f) })
                        {
                            _g.FillEllipse(dots, dx - 0.06f, dy - 0.06f, 0.12f, 0.12f);
                        }
                    }

                    Line(0.6f, new(0, 0.95f), new(0, 1.78f));
                    break;
                case Outfit.Magical:
                    Shape(Poly(-0.42f, 0.86f, -0.5f, 1.2f, -1.05f, 1.75f, -0.5f, 1.9f, 0f, 1.82f, 0.5f, 1.9f, 1.05f, 1.75f, 0.5f, 1.2f, 0.42f, 0.86f), Pink);
                    Shape(Poly(-0.85f, 1.7f, -0.4f, 1.98f, 0f, 1.9f, 0.4f, 1.98f, 0.85f, 1.7f, 0f, 1.78f), White, 0.7f);
                    Bowtie(0, 1.05f, 0.3f, PinkHeart);
                    Ellipse(0, 1.05f, 0.08f, 0.08f, Butter, 0.6f);
                    break;
                case Outfit.Winter:
                    Shape(Poly(-0.6f, 0.86f, -0.85f, 1.55f, -0.75f, 1.95f, 0.75f, 1.95f, 0.85f, 1.55f, 0.6f, 0.86f), Color.FromArgb(0xFF, 0xD2, 0x9E));
                    foreach (var y in new[] { 1.25f, 1.5f, 1.75f })
                    {
                        Ellipse(0.12f, y, 0.06f, 0.06f, Color.FromArgb(0xB8, 0x82, 0x66), 0.6f);
                    }

                    Shape(Poly(-0.55f, 0.82f, -0.5f, 1.05f, 0.5f, 1.05f, 0.55f, 0.82f), Color.FromArgb(0xFF, 0x8A, 0x9E)); // scarf
                    using (var tail = Capsule(new PointF(-0.3f, 1.0f), new PointF(-0.4f, 1.5f), 0.1f))
                    {
                        Shape(tail, Color.FromArgb(0xFF, 0x8A, 0x9E), 0.8f);
                    }

                    break;
                case Outfit.Fashion:
                    Shape(Poly(-0.7f, 1.35f, -0.85f, 1.85f, 0f, 1.92f, 0.85f, 1.85f, 0.7f, 1.35f), Color.FromArgb(0xFF, 0x8E, 0xB6));
                    Shape(Poly(-0.5f, 0.86f, -0.62f, 1.4f, 0.62f, 1.4f, 0.5f, 0.86f), Cream);
                    Shape(Poly(-0.5f, 0.86f, -0.62f, 1.4f, -0.22f, 1.4f, -0.12f, 0.95f), Color.FromArgb(0xB4, 0xD8, 0xF4), 0.8f); // jacket
                    Shape(Poly(0.5f, 0.86f, 0.62f, 1.4f, 0.22f, 1.4f, 0.12f, 0.95f), Color.FromArgb(0xB4, 0xD8, 0xF4), 0.8f);
                    Heart(0, 1.18f, 0.12f, PinkHeart, local: true);
                    break;
            }
        }

        private void Bowtie(float cx, float cy, float s, Color c)
        {
            using var left = new GraphicsPath();
            left.AddPolygon([new PointF(cx, cy), new PointF(cx - s * 1.4f, cy - s * 0.7f), new PointF(cx - s * 1.3f, cy + s * 0.7f)]);
            Shape(left, c, 0.7f);
            using var right = new GraphicsPath();
            right.AddPolygon([new PointF(cx, cy), new PointF(cx + s * 1.4f, cy - s * 0.7f), new PointF(cx + s * 1.3f, cy + s * 0.7f)]);
            Shape(right, c, 0.7f);
            Ellipse(cx, cy, s * 0.32f, s * 0.32f, c, 0.7f);
        }

        private void Arms(GirlSpec s)
        {
            var sleeve = s.Outfit switch
            {
                Outfit.Sweater or Outfit.CatHoodie or Outfit.Magical => Pink, Outfit.Pajamas => Lavender, Outfit.Winter => Color.FromArgb(0xFF, 0xD2, 0x9E),
                Outfit.Fashion => Color.FromArgb(0xB4, 0xD8, 0xF4), Outfit.Sailor => White, _ => SkinC,
            };
            var longSleeves = s.Outfit is not (Outfit.Dress or Outfit.Magical);
            void Arm(PointF shoulder, PointF hand)
            {
                using var arm = Capsule(shoulder, hand, 0.13f);
                Shape(arm, longSleeves ? sleeve : SkinC);
                Ellipse(hand.X, hand.Y, 0.14f, 0.14f, s.Outfit == Outfit.Winter ? PinkHeart : SkinC, 0.8f);
            }

            switch (s.Pose)
            {
                case Pose.Wave:
                    Arm(new(-0.45f, 1.0f), new(-0.62f, 1.55f));
                    Arm(new(0.45f, 1.0f), new(1.0f, 0.3f));
                    Arc(1.0f, 0.3f, 0.35f, 0.35f, -60, 40, 0.7f);
                    Arc(1.0f, 0.3f, 0.48f, 0.48f, -60, 40, 0.7f);
                    break;
                case Pose.Peace:
                    Arm(new(-0.45f, 1.0f), new(-0.62f, 1.55f));
                    Arm(new(0.45f, 1.0f), new(0.82f, 0.5f));
                    using (var f1 = Capsule(new PointF(0.8f, 0.45f), new PointF(0.72f, 0.12f), 0.05f))
                    {
                        Shape(f1, SkinC, 0.7f);
                    }

                    using (var f2 = Capsule(new PointF(0.86f, 0.45f), new PointF(0.98f, 0.15f), 0.05f))
                    {
                        Shape(f2, SkinC, 0.7f);
                    }

                    if (s.Outfit == Outfit.Fashion)
                    {
                        Handbag(-0.75f, 1.75f, 0.32f);
                    }

                    break;
                case Pose.Hug:
                case Pose.Sleep:
                    Plush(0, 1.35f, s.Pose == Pose.Sleep ? Peach : White);
                    Arm(new(-0.45f, 1.0f), new(-0.2f, 1.35f));
                    Arm(new(0.45f, 1.0f), new(0.2f, 1.35f));
                    break;
                case Pose.Jump:
                    Arm(new(-0.45f, 1.0f), new(-0.95f, 0.45f));
                    Arm(new(0.45f, 1.0f), new(1.0f, 0.4f));
                    if (s.Outfit == Outfit.Magical)
                    {
                        Line(0.9f, new(1.0f, 0.4f), new(1.3f, -0.25f));
                        StarShape(1.36f, -0.36f, 0.26f, Butter);
                    }

                    break;
                default:
                    Arm(new(-0.45f, 1.0f), new(-0.62f, 1.55f));
                    Arm(new(0.45f, 1.0f), new(0.62f, 1.55f));
                    break;
            }
        }

        private void Plush(float cx, float cy, Color c)
        {
            Ellipse(cx - 0.22f, cy - 0.32f, 0.12f, 0.12f, c, 0.7f);
            Ellipse(cx + 0.22f, cy - 0.32f, 0.12f, 0.12f, c, 0.7f);
            Ellipse(cx, cy, 0.34f, 0.3f, c, 0.8f);
            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, cx - 0.13f, cy - 0.06f, 0.06f, 0.07f);
            _g.FillEllipse(dark, cx + 0.07f, cy - 0.06f, 0.06f, 0.07f);
            Soft(cx, cy + 0.08f, 0.1f, 0.06f, Color.FromArgb(0xFF, 0xB0, 0xC4));
        }

        private void Head(GirlSpec s)
        {
            Ellipse(0, 0, 1.04f, 0.95f, SkinC);
            // A soft shadow under the bangs.
            Soft(0, -0.28f, 0.95f, 0.22f, WithAlpha(SkinShade, 170));
            // Blush.
            Soft(-0.62f, 0.38f, 0.2f, 0.11f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            Soft(0.62f, 0.38f, 0.2f, 0.11f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            foreach (var side in new[] { -1f, 1f })
            {
                for (var k = 0; k < 3; k++)
                {
                    Line(0.45f, new(side * 0.52f + k * 0.08f, 0.42f), new(side * 0.52f + k * 0.08f + 0.05f, 0.33f));
                }
            }

            Eyes(s);
            Mouth(s.Face);
        }

        private void Eyes(GirlSpec s)
        {
            void Open(float cx)
            {
                using var iris = new GraphicsPath();
                iris.AddEllipse(cx - 0.17f, 0.0f, 0.34f, 0.44f);
                using var brush = new LinearGradientBrush(new RectangleF(cx - 0.17f, -0.01f, 0.34f, 0.46f), Mix(s.Eyes, Color.Black, 0.45), Mix(s.Eyes, White, 0.25), LinearGradientMode.Vertical);
                _g.FillPath(brush, iris);
                Ink(iris, 0.8f);
                Arc(cx, 0.08f, 0.22f, 0.16f, 195, 150, 1.5f); // lashes
                using var hi = new SolidBrush(White);
                _g.FillEllipse(hi, cx - 0.12f, 0.06f, 0.15f, 0.17f);
                _g.FillEllipse(hi, cx + 0.04f, 0.3f, 0.07f, 0.07f);
            }

            void Closed(float cx, bool happy)
            {
                if (happy)
                {
                    Arc(cx, 0.28f, 0.16f, 0.13f, 190, 160, 1.3f); // ^
                }
                else
                {
                    Arc(cx, 0.08f, 0.17f, 0.13f, 20, 140, 1.3f); // sleepy, curved down
                }
            }

            switch (s.Face)
            {
                case Face.Happy:
                    Closed(-0.42f, true);
                    Closed(0.42f, true);
                    break;
                case Face.Wink:
                    Open(-0.42f);
                    Closed(0.42f, true);
                    break;
                case Face.Goofy:
                    Line(1.2f, new(-0.58f, 0.1f), new(-0.32f, 0.22f), new(-0.58f, 0.34f));
                    Line(1.2f, new(0.58f, 0.1f), new(0.32f, 0.22f), new(0.58f, 0.34f));
                    break;
                case Face.Sleepy:
                    Closed(-0.42f, false);
                    Closed(0.42f, false);
                    break;
                default:
                    Open(-0.42f);
                    Open(0.42f);
                    break;
            }
        }

        private void Mouth(Face face)
        {
            switch (face)
            {
                case Face.Happy:
                case Face.Goofy:
                {
                    using var m = new GraphicsPath();
                    m.AddArc(-0.13f, 0.4f, 0.26f, 0.24f, 0, 180);
                    m.CloseFigure();
                    Shape(m, Color.FromArgb(0xF0, 0x72, 0x92), 0.8f);
                    if (face == Face.Goofy)
                    {
                        Ellipse(0.04f, 0.6f, 0.07f, 0.06f, Color.FromArgb(0xFF, 0x9E, 0xB4), 0.6f);
                    }

                    break;
                }

                case Face.Surprised:
                    Ellipse(0, 0.55f, 0.07f, 0.09f, Color.FromArgb(0xF0, 0x72, 0x92), 0.8f);
                    break;
                case Face.Sleepy:
                    Arc(0, 0.5f, 0.06f, 0.05f, 0, 180, 0.8f);
                    break;
                default:
                    Arc(-0.08f, 0.5f, 0.08f, 0.07f, 0, 180, 0.9f); // ω
                    Arc(0.08f, 0.5f, 0.08f, 0.07f, 0, 180, 0.9f);
                    break;
            }
        }

        private void HairFront(GirlSpec s)
        {
            var c = s.HairColor;
            using var bangs = new GraphicsPath();
            bangs.AddBezier(-1.08f, 0.15f, -1.2f, -0.6f, -0.6f, -1.12f, 0f, -1.12f);
            bangs.AddBezier(0f, -1.12f, 0.6f, -1.12f, 1.2f, -0.6f, 1.08f, 0.15f);
            bangs.AddLines([new PointF(1.08f, 0.15f), new PointF(0.82f, -0.38f), new PointF(0.62f, -0.08f), new PointF(0.4f, -0.5f), new PointF(0.12f, -0.12f),
                new PointF(-0.1f, -0.52f), new PointF(-0.36f, -0.1f), new PointF(-0.58f, -0.45f), new PointF(-0.8f, -0.05f), new PointF(-1.08f, 0.15f)]);
            bangs.CloseFigure();
            Shape(bangs, c);
            // Side locks framing the face.
            if (s.Hair != Hair.Buns)
            {
                foreach (var side in new[] { -1f, 1f })
                {
                    using var lockPath = new GraphicsPath();
                    lockPath.AddPolygon([new PointF(side * 1.06f, -0.05f), new PointF(side * 0.9f, 0.7f), new PointF(side * 0.78f, 0.3f), new PointF(side * 0.86f, -0.1f)]);
                    Shape(lockPath, c, 0.8f);
                }
            }

            // The anime "angel ring" of light on the hair.
            using var shine = new Pen(Color.FromArgb(200, 255, 255, 255), 0.09f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _g.DrawArc(shine, -0.75f, -0.95f, 1.5f, 0.75f, 200, 40);
            _g.DrawArc(shine, -0.75f, -0.95f, 1.5f, 0.75f, 255, 30);
            _g.DrawArc(shine, -0.75f, -0.95f, 1.5f, 0.75f, 300, 35);
        }

        private void Accessory(GirlSpec s)
        {
            switch (s.Extra)
            {
                case Extra.Bow:
                    Bowtie(0.62f, -0.92f, 0.24f, PinkHeart);
                    break;
                case Extra.Clip:
                    StarShape(-0.62f, -0.72f, 0.18f, Butter);
                    break;
                case Extra.Earmuffs:
                    Arc(0, -0.1f, 1.08f, 1.0f, 200, 140, 1.4f);
                    Ellipse(-1.05f, 0.05f, 0.26f, 0.26f, White);
                    Ellipse(1.05f, 0.05f, 0.26f, 0.26f, White);
                    break;
            }
        }

        private void Zzz(float x, float y)
        {
            using var font = new Font("Segoe Print", 0.42f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Lavender);
            _g.DrawString("z", font, brush, x, y + 0.3f);
            _g.DrawString("Z", font, brush, x + 0.25f, y);
            _g.DrawString("z", font, brush, x + 0.55f, y - 0.25f);
        }

        private void StarShape(float cx, float cy, float r, Color c)
        {
            using var p = new GraphicsPath();
            p.AddClosedCurve(Art.Star(cx, cy, r, r * 0.5f, 5), 0.15f);
            Shape(p, c, 0.8f);
        }

        // ============================================================== animals (head radius = 1)

        public void Kitten(float headPx, Color fur)
        {
            var state = Begin(headPx);
            Shape(Poly(-0.7f, 0.7f, -0.85f, 1.5f, 0.85f, 1.5f, 0.7f, 0.7f), fur); // loaf
            Line(1, new(0.85f, 1.3f), new(1.4f, 1.3f), new(1.45f, 0.7f), new(1.15f, 0.75f));
            foreach (var side in new[] { -1f, 1f })
            {
                using var ear = new GraphicsPath();
                ear.AddPolygon([new PointF(side * 0.4f, -0.8f), new PointF(side * 0.95f, -1.25f), new PointF(side * 1.0f, -0.4f)]);
                Shape(ear, fur);
                Soft(side * 0.82f, -0.78f, 0.1f, 0.16f, Color.FromArgb(160, 0xFF, 0xA8, 0xC0));
            }

            Ellipse(0, 0, 1.15f, 0.92f, fur);
            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, -0.52f, -0.08f, 0.2f, 0.26f);
            _g.FillEllipse(dark, 0.32f, -0.08f, 0.2f, 0.26f);
            using var hi = new SolidBrush(White);
            _g.FillEllipse(hi, -0.48f, -0.04f, 0.08f, 0.08f);
            _g.FillEllipse(hi, 0.36f, -0.04f, 0.08f, 0.08f);
            Soft(-0.68f, 0.32f, 0.18f, 0.1f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            Soft(0.68f, 0.32f, 0.18f, 0.1f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            Ellipse(0, 0.22f, 0.06f, 0.045f, Color.FromArgb(0xFF, 0x8E, 0xAE), 0.5f);
            Arc(-0.08f, 0.32f, 0.08f, 0.07f, 0, 180, 0.8f);
            Arc(0.08f, 0.32f, 0.08f, 0.07f, 0, 180, 0.8f);
            foreach (var side in new[] { -1f, 1f })
            {
                Line(0.6f, new(side * 0.6f, 0.15f), new(side * 1.3f, 0.05f));
                Line(0.6f, new(side * 0.6f, 0.28f), new(side * 1.3f, 0.32f));
            }

            End(state);
        }

        public void Puppy(float headPx)
        {
            var state = Begin(headPx);
            var fur = Cream;
            var ears = Color.FromArgb(0xC8, 0x96, 0x78);
            Shape(Poly(-0.65f, 0.7f, -0.8f, 1.5f, 0.8f, 1.5f, 0.65f, 0.7f), fur);
            Ellipse(0, 0, 1.1f, 0.95f, fur);
            foreach (var side in new[] { -1f, 1f })
            {
                Shape(Poly(side * 0.75f, -0.75f, side * 1.3f, -0.4f, side * 1.25f, 0.45f, side * 0.95f, 0.3f), ears);
            }

            Soft(0.4f, -0.05f, 0.3f, 0.26f, Color.FromArgb(150, 0xE0, 0xB8, 0x98)); // eye patch
            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, -0.5f, -0.1f, 0.2f, 0.24f);
            _g.FillEllipse(dark, 0.3f, -0.1f, 0.2f, 0.24f);
            using var hi = new SolidBrush(White);
            _g.FillEllipse(hi, -0.46f, -0.06f, 0.08f, 0.08f);
            _g.FillEllipse(hi, 0.34f, -0.06f, 0.08f, 0.08f);
            Ellipse(0, 0.25f, 0.13f, 0.09f, InkColor, 0.5f);
            using var tongue = new GraphicsPath();
            tongue.AddArc(-0.09f, 0.32f, 0.18f, 0.22f, 0, 180);
            tongue.CloseFigure();
            Shape(tongue, Color.FromArgb(0xFF, 0x8E, 0xAE), 0.6f);
            Soft(-0.66f, 0.3f, 0.16f, 0.09f, Color.FromArgb(110, 0xFF, 0x8E, 0xAE));
            Soft(0.66f, 0.3f, 0.16f, 0.09f, Color.FromArgb(110, 0xFF, 0x8E, 0xAE));
            End(state);
        }

        public void Shiba(float headPx)
        {
            var state = Begin(headPx);
            var fur = Color.FromArgb(0xF4, 0xB0, 0x6A);
            Shape(Poly(-0.7f, 0.7f, -0.85f, 1.5f, 0.85f, 1.5f, 0.7f, 0.7f), fur);
            Ellipse(0, 1.15f, 0.42f, 0.32f, Cream, 0.6f);
            using (var tail = new GraphicsPath())
            {
                tail.AddEllipse(0.75f, 0.55f, 0.6f, 0.55f);
                Shape(tail, fur);
                Arc(1.05f, 0.82f, 0.14f, 0.13f, 0, 300, 0.7f);
            }

            foreach (var side in new[] { -1f, 1f })
            {
                using var ear = new GraphicsPath();
                ear.AddPolygon([new PointF(side * 0.35f, -0.78f), new PointF(side * 0.85f, -1.3f), new PointF(side * 1.0f, -0.45f)]);
                Shape(ear, fur);
                Soft(side * 0.78f, -0.78f, 0.1f, 0.18f, Cream);
            }

            Ellipse(0, 0, 1.15f, 0.92f, fur);
            using (var cheeks = new GraphicsPath())
            {
                cheeks.AddEllipse(-0.95f, 0.02f, 1.9f, 0.85f);
                using var b = new SolidBrush(Cream);
                var clip = _g.Clip;
                using var head = new GraphicsPath();
                head.AddEllipse(-1.15f, -0.92f, 2.3f, 1.84f);
                _g.SetClip(head, CombineMode.Intersect);
                _g.FillPath(b, cheeks);
                _g.Clip = clip;
            }

            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, -0.48f, -0.12f, 0.17f, 0.2f);
            _g.FillEllipse(dark, 0.31f, -0.12f, 0.17f, 0.2f);
            using var brow = new SolidBrush(Cream);
            _g.FillEllipse(brow, -0.47f, -0.38f, 0.15f, 0.1f);
            _g.FillEllipse(brow, 0.32f, -0.38f, 0.15f, 0.1f);
            Ellipse(0, 0.2f, 0.1f, 0.07f, InkColor, 0.5f);
            Arc(-0.08f, 0.3f, 0.08f, 0.07f, 0, 180, 0.8f);
            Arc(0.08f, 0.3f, 0.08f, 0.07f, 0, 180, 0.8f);
            Soft(-0.68f, 0.3f, 0.16f, 0.09f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            Soft(0.68f, 0.3f, 0.16f, 0.09f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            End(state);
        }

        public void Bunny(float headPx)
        {
            var state = Begin(headPx);
            Shape(Poly(-0.6f, 0.72f, -0.75f, 1.5f, 0.75f, 1.5f, 0.6f, 0.72f), White);
            foreach (var side in new[] { -1f, 1f })
            {
                Ellipse(side * 0.42f, -1.3f, 0.24f, 0.62f, White);
                Soft(side * 0.42f, -1.25f, 0.1f, 0.42f, Color.FromArgb(170, 0xFF, 0xB4, 0xCA));
            }

            Ellipse(0, 0, 1.05f, 0.9f, White);
            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, -0.46f, -0.05f, 0.17f, 0.2f);
            _g.FillEllipse(dark, 0.29f, -0.05f, 0.17f, 0.2f);
            Ellipse(0, 0.22f, 0.07f, 0.05f, Color.FromArgb(0xFF, 0x8E, 0xAE), 0.5f);
            Arc(0, 0.32f, 0.07f, 0.06f, 0, 180, 0.8f);
            Soft(-0.62f, 0.3f, 0.18f, 0.1f, Color.FromArgb(130, 0xFF, 0x8E, 0xAE));
            Soft(0.62f, 0.3f, 0.18f, 0.1f, Color.FromArgb(130, 0xFF, 0x8E, 0xAE));
            Bowtie(0.55f, -0.78f, 0.16f, BabyBlue);
            End(state);
        }

        public void Hamster(float headPx)
        {
            var state = Begin(headPx);
            var fur = Color.FromArgb(0xFF, 0xD8, 0xA8);
            Ellipse(-0.62f, -0.78f, 0.24f, 0.22f, fur);
            Ellipse(0.62f, -0.78f, 0.24f, 0.22f, fur);
            Ellipse(0, 0.2f, 1.15f, 1.05f, fur);
            using (var belly = new GraphicsPath())
            {
                belly.AddEllipse(-0.7f, 0.05f, 1.4f, 1.1f);
                using var b = new SolidBrush(Cream);
                _g.FillPath(b, belly);
            }

            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, -0.5f, -0.3f, 0.17f, 0.2f);
            _g.FillEllipse(dark, 0.33f, -0.3f, 0.17f, 0.2f);
            Soft(-0.62f, 0.1f, 0.24f, 0.17f, Color.FromArgb(150, 0xFF, 0x9E, 0xB8));
            Soft(0.62f, 0.1f, 0.24f, 0.17f, Color.FromArgb(150, 0xFF, 0x9E, 0xB8));
            Arc(-0.07f, 0.05f, 0.07f, 0.06f, 0, 180, 0.8f);
            Arc(0.07f, 0.05f, 0.07f, 0.06f, 0, 180, 0.8f);
            Ellipse(0, 0.55f, 0.16f, 0.22f, Color.FromArgb(0xB8, 0x8C, 0x6A), 0.6f); // a seed
            Ellipse(-0.18f, 0.52f, 0.1f, 0.08f, fur, 0.6f);
            Ellipse(0.18f, 0.52f, 0.1f, 0.08f, fur, 0.6f);
            End(state);
        }

        // ============================================================== little things (size = about half the width)

        public void Heart(float px, Color c)
        {
            var state = Begin(px);
            Heart(0, 0, 1, c, local: true);
            End(state);
        }

        private void Heart(float cx, float cy, float s, Color c, bool local)
        {
            using var p = Art.Heart(cx, cy, s);
            Shape(p, c);
            Soft(cx - s * 0.4f, cy - s * 0.3f, s * 0.16f, s * 0.12f, Color.FromArgb(200, 255, 255, 255));
        }

        public void Star(float px, Color c)
        {
            var state = Begin(px, _rng.Next(-20, 20));
            StarShape(0, 0, 1, c);
            Soft(-0.2f, -0.2f, 0.14f, 0.1f, Color.FromArgb(200, 255, 255, 255));
            End(state);
        }

        public void Sparkle(float px)
        {
            var state = Begin(px);
            using var p = new GraphicsPath();
            p.AddClosedCurve([new PointF(0, -1), new PointF(0.18f, -0.18f), new PointF(1, 0), new PointF(0.18f, 0.18f), new PointF(0, 1), new PointF(-0.18f, 0.18f), new PointF(-1, 0), new PointF(-0.18f, -0.18f)], 0.1f);
            Shape(p, Butter, 0.8f);
            using var small = new GraphicsPath();
            small.AddClosedCurve([new PointF(1.1f, -1.1f), new PointF(1.18f, -0.88f), new PointF(1.4f, -0.8f), new PointF(1.18f, -0.72f), new PointF(1.1f, -0.5f), new PointF(1.02f, -0.72f), new PointF(0.8f, -0.8f), new PointF(1.02f, -0.88f)], 0.1f);
            Shape(small, Pink, 0.6f);
            End(state);
        }

        public void Flower(float px, Color petal)
        {
            var state = Begin(px, _rng.Next(0, 70));
            for (var i = 0; i < 5; i++)
            {
                var a = i * MathF.PI * 2 / 5;
                Ellipse(MathF.Cos(a) * 0.55f, MathF.Sin(a) * 0.55f, 0.45f, 0.45f, petal);
            }

            Ellipse(0, 0, 0.34f, 0.34f, Butter);
            End(state);
        }

        public void Bow(float px, Color c)
        {
            var state = Begin(px, _rng.Next(-15, 15));
            Bowtie(0, 0, 0.7f, c);
            using var tails = new GraphicsPath();
            tails.AddPolygon([new PointF(-0.1f, 0.1f), new PointF(-0.5f, 0.95f), new PointF(-0.25f, 0.85f), new PointF(0, 0.2f)]);
            Shape(tails, c, 0.7f);
            using var tails2 = new GraphicsPath();
            tails2.AddPolygon([new PointF(0.1f, 0.1f), new PointF(0.5f, 0.95f), new PointF(0.25f, 0.85f), new PointF(0, 0.2f)]);
            Shape(tails2, c, 0.7f);
            End(state);
        }

        public void Note(float px)
        {
            var state = Begin(px, _rng.Next(-15, 15));
            Ellipse(-0.45f, 0.6f, 0.32f, 0.24f, Lavender);
            Ellipse(0.55f, 0.4f, 0.32f, 0.24f, Lavender);
            using var stem = new GraphicsPath();
            stem.AddPolygon([new PointF(-0.15f, 0.6f), new PointF(-0.15f, -0.8f), new PointF(0.85f, -1.0f), new PointF(0.85f, 0.4f), new PointF(0.78f, 0.4f), new PointF(0.78f, -0.6f), new PointF(-0.08f, -0.42f), new PointF(-0.08f, 0.6f)]);
            Shape(stem, Lavender, 0.7f);
            End(state);
        }

        public void Cloud(float px)
        {
            var state = Begin(px);
            using var p = new GraphicsPath();
            p.AddArc(-1.0f, -0.2f, 0.7f, 0.7f, 90, 180);
            p.AddArc(-0.65f, -0.7f, 0.8f, 0.8f, 180, 180);
            p.AddArc(0.05f, -0.55f, 0.75f, 0.75f, 200, 160);
            p.AddArc(0.45f, -0.15f, 0.6f, 0.6f, 270, 180);
            p.CloseFigure();
            Shape(p, White);
            using var dark = new SolidBrush(InkColor);
            _g.FillEllipse(dark, -0.3f, 0f, 0.09f, 0.11f);
            _g.FillEllipse(dark, 0.15f, 0f, 0.09f, 0.11f);
            Soft(-0.45f, 0.18f, 0.12f, 0.07f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            Soft(0.35f, 0.18f, 0.12f, 0.07f, Color.FromArgb(120, 0xFF, 0x8E, 0xAE));
            End(state);
        }

        public void Candy(float px)
        {
            var state = Begin(px, _rng.Next(-30, 30));
            using var l = new GraphicsPath();
            l.AddPolygon([new PointF(-0.45f, 0), new PointF(-1.0f, -0.4f), new PointF(-1.0f, 0.4f)]);
            Shape(l, Pink, 0.7f);
            using var r = new GraphicsPath();
            r.AddPolygon([new PointF(0.45f, 0), new PointF(1.0f, -0.4f), new PointF(1.0f, 0.4f)]);
            Shape(r, Pink, 0.7f);
            Ellipse(0, 0, 0.55f, 0.45f, Mint);
            Line(0.6f, new(-0.25f, -0.35f), new(0.1f, 0.4f));
            Line(0.6f, new(0.1f, -0.42f), new(0.35f, 0.25f));
            End(state);
        }

        public void Strawberry(float px)
        {
            var state = Begin(px);
            using var p = new GraphicsPath();
            p.AddBezier(0, 1, -1.1f, 0.3f, -0.8f, -0.6f, 0, -0.55f);
            p.AddBezier(0, -0.55f, 0.8f, -0.6f, 1.1f, 0.3f, 0, 1);
            Shape(p, Color.FromArgb(0xFF, 0x8C, 0xA6));
            using var seeds = new SolidBrush(Butter);
            foreach (var (x, y) in new[] { (-0.3f, -0.1f), (0.25f, -0.15f), (0f, 0.2f), (-0.25f, 0.45f), (0.25f, 0.42f) })
            {
                _g.FillEllipse(seeds, x - 0.05f, y - 0.06f, 0.1f, 0.12f);
            }

            Shape(Poly(-0.5f, -0.6f, -0.15f, -0.75f, 0f, -1.0f, 0.15f, -0.75f, 0.5f, -0.6f, 0f, -0.45f), Mint, 0.7f);
            End(state);
        }

        public void Handbag(float px)
        {
            var state = Begin(px, _rng.Next(-10, 10));
            Handbag(0, 0, 1);
            End(state);
        }

        private void Handbag(float cx, float cy, float s)
        {
            Arc(cx, cy - s * 0.3f, s * 0.45f, s * 0.5f, 180, 180, 0.9f);
            using var bag = new GraphicsPath();
            bag.AddPolygon([new PointF(cx - s * 0.75f, cy - s * 0.3f), new PointF(cx + s * 0.75f, cy - s * 0.3f), new PointF(cx + s * 0.9f, cy + s * 0.7f), new PointF(cx - s * 0.9f, cy + s * 0.7f)]);
            Shape(bag, PinkHeart, 0.8f);
            Heart(cx, cy + s * 0.2f, s * 0.25f, Butter, local: true);
        }

        public void Lipstick(float px)
        {
            var state = Begin(px, 20);
            using var top = new GraphicsPath();
            top.AddPolygon([new PointF(-0.3f, -0.2f), new PointF(-0.3f, -0.8f), new PointF(0.3f, -1.0f), new PointF(0.3f, -0.2f)]);
            Shape(top, Color.FromArgb(0xF0, 0x5E, 0x8E), 0.7f);
            using var body = Art.RoundRect(new RectangleF(-0.4f, -0.2f, 0.8f, 1.2f), 0.1f);
            Shape(body, Lavender, 0.8f);
            End(state);
        }

        public void Shoe(float px)
        {
            var state = Begin(px, -10);
            using var p = new GraphicsPath();
            p.AddBezier(-1, 0.4f, -1.05f, -0.3f, -0.4f, -0.35f, 0.1f, -0.1f);
            p.AddBezier(0.1f, -0.1f, 0.6f, -0.2f, 1.05f, 0, 1, 0.4f);
            p.CloseFigure();
            Shape(p, Color.FromArgb(0xFF, 0x96, 0xBC));
            Line(0.8f, new(-0.35f, -0.25f), new(0.25f, -0.4f));
            Ellipse(0.25f, -0.4f, 0.09f, 0.09f, Butter, 0.6f);
            End(state);
        }

        public void Text(string text, float px, Color c)
        {
            var family = text.Any(ch => ch > 0x3000) ? "Yu Gothic UI" : "Segoe Print";
            using var font = new Font(family, px * SS, FontStyle.Bold, GraphicsUnit.Pixel);
            var size = _g.MeasureString(text, font);
            var state = _g.Save();
            _g.TranslateTransform(_x, _y);
            _g.RotateTransform(_rng.Next(-8, 8));
            using var path = new GraphicsPath();
            path.AddString(text, font.FontFamily, (int)font.Style, font.Size, new PointF(-size.Width / 2, -size.Height / 2), StringFormat.GenericDefault);
            using var outline = new Pen(White, 4 * SS) { LineJoin = LineJoin.Round };
            _g.DrawPath(outline, path);
            using var fill = new SolidBrush(Mix(c, InkColor, 0.25));
            _g.FillPath(fill, path);
            _g.Restore(state);
        }
    }
}

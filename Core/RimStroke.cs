using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;

namespace MacDock.Core;

/// <summary>
/// The measured Apple Liquid Glass rim algorithm, shared by the Dock icons (<see cref="IconArt"/>) and the glass
/// plates / island (<c>GlassStyle</c>) so the edges of everything on screen follow one rule:
/// <list type="bullet">
/// <item>White / light plates: an outer hairline in the measured neutral grey (208–237 in light mode; a brighter
///   cool grey 224–250 in dark mode) plus a white inner bevel band just inside it.</item>
/// <item>Dark / coloured / fill plates: a single translucent white glass "key line" (3%–20% alpha in light mode,
///   13%–30% in dark mode) — no black shadow stroke, no inner bevel.</item>
/// </list>
/// The colour is not a plain vertical fade: it runs around the squircle perimeter through the measured curve
/// (brightest at the top-left corner, darkest at the bottom-left; screen angles 0° = right, 90° = down, clockwise).
/// WPF has no conic-gradient brush, so the outline is flattened and stroked segment by segment, each taking the
/// colour for its midpoint angle from <see cref="WhiteRimInk"/>; pens are cached (only a few dozen distinct colours).
/// </summary>
internal static class RimStroke
{
    public const byte LightKeyRimLo = 0x08;   // 3% white at the darkest (bottom-left)
    public const byte LightKeyRimHi = 0x33;   // 20% white at the brightest (top-left)
    public const byte DarkKeyRimLo = 0x22;    // 13% white at the darkest
    public const byte DarkKeyRimHi = 0x4D;    // 30% white at the brightest
    public const byte DarkWhiteRimLo = 0xE0;  // 224 at the darkest
    public const byte DarkWhiteRimHi = 0xFA;  // 250 at the brightest
    public const byte WhiteBevelAlpha = 0x80;
    // Hairline stroke widths relative to the plate's short side (128px icon canvas ≈ 1px rim + 1.3px bevel;
    // small plates clamp at 0.85 / 0.75 DIU so the line never disappears).
    public const double RimRatio = 0.008, BevelRatio = 0.010;

    /// <summary>Measured stroke shade at screen angles (0° = right, 90° = down, 180° = left, 270° = up); each entry is (angle°, final grey 0–255).</summary>
    static readonly (double Angle, double Shade)[] WhiteRimInk =
    {
        (0, 222.3), (10, 222.8), (17.4, 223), (28, 224), (40, 223.6), (52, 223), (62, 222.3),
        (72.6, 220.2), (82.8, 217.3), (90, 216), (98.8, 213.2), (107.3, 211),
        (116, 208), (122, 207.6), (130, 208), (140, 209.2), (152, 212.5), (156, 215.5), (160, 219.2),
        (162.6, 221), (170, 223.5), (178, 226), (186, 228.3), (197.3, 231),
        (205, 234), (212, 235.8), (220, 236.4), (225, 236.7), (232, 236.2), (242, 235.4), (252.7, 235),
        (256, 233.7), (262, 232.7), (270, 232.2), (275, 230.3), (287.4, 228),
        (295, 226.3), (305, 224.8), (315, 224.3), (325, 223.8), (332, 222.2), (342.7, 221), (350, 221.5),
        (360, 222.3),
    };
    static readonly double WhiteRimLo = WhiteRimInk.Min(s => s.Shade);
    static readonly double WhiteRimHi = WhiteRimInk.Max(s => s.Shade);

    static readonly ConcurrentDictionary<long, Pen> RoundPens = new();
    static readonly ConcurrentDictionary<long, Pen> FlatPens = new();

    /// <summary>外沿主描边线宽（DIU）：图标按边长比例，玻璃板按短边；最小 0.85 DIU 发丝线。</summary>
    public static double RimWidth(double side) => Math.Max(0.85, side * RimRatio);

    /// <summary>内沿倒角带宽度（DIU，仅白色/浅色样式有）。</summary>
    public static double BevelWidth(double side) => Math.Max(0.75, side * BevelRatio);

    /// <summary>实测标尺归一化：0 = 左下最暗、1 = 左上最亮，环形单调。</summary>
    public static double RimNorm(double angle) =>
        Math.Clamp((RimShade(angle) - WhiteRimLo) / (WhiteRimHi - WhiteRimLo), 0, 1);

    /// <summary>白色/浅色板的描边取色：浅色模式用实测的中性灰（208–237），深色模式换更亮的冷灰（224–250）。</summary>
    public static Color WhiteShade(double angle, bool dark)
    {
        double t = RimNorm(angle);
        byte gray = dark
            ? (byte)Math.Round(DarkWhiteRimLo + (DarkWhiteRimHi - DarkWhiteRimLo) * t)
            : (byte)Math.Round(WhiteRimLo + (WhiteRimHi - WhiteRimLo) * t);
        return Color.FromRgb(gray, gray, gray);
    }

    /// <summary>深色/彩色/暗色玻璃的 key line 取色：半透明白色玻璃高光，深色模式更亮（13%–30% vs 3%–20%）。</summary>
    public static Color KeyLineInk(double angle, bool dark)
    {
        double t = RimNorm(angle);
        byte alpha = dark
            ? (byte)Math.Round(DarkKeyRimLo + (DarkKeyRimHi - DarkKeyRimLo) * t)
            : (byte)Math.Round(LightKeyRimLo + (LightKeyRimHi - LightKeyRimLo) * t);
        return Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);
    }

    /// <summary>沿周长角度在实测标尺上线性插值；0° 与 360° 同色，首尾相接。</summary>
    public static double RimShade(double angle)
    {
        if (angle <= WhiteRimInk[0].Angle) return WhiteRimInk[0].Shade;
        for (int i = 1; i < WhiteRimInk.Length; i++)
        {
            var (a1, s1) = WhiteRimInk[i];
            if (angle > a1) continue;
            var (a0, s0) = WhiteRimInk[i - 1];
            return s0 + (s1 - s0) * (angle - a0) / (a1 - a0);
        }
        return WhiteRimInk[^1].Shade;
    }

    /// <summary>
    /// Angle around the outline for the measured curve. Coordinates are normalised to the bounding box's half-extents
    /// first, so a square icon and a long thin glass plate map their four corners to the same angles (TL 225°,
    /// TR 315°, BL 135°, BR 45°): the top-left → bottom-left gradient runs along the plate's long edges too, instead
    /// of being squeezed into 40° of the scale (which read as a flat colour on the Dock).
    /// </summary>
    public static double PerimeterAngle(double x, double y, double cx, double cy, double halfW, double halfH)
    {
        double angle = Math.Atan2((y - cy) / Math.Max(halfH, 1e-6), (x - cx) / Math.Max(halfW, 1e-6)) * 180 / Math.PI;
        return angle < 0 ? angle + 360 : angle;
    }

    /// <summary>
    /// Icon version: the squircle outline is stroked piece by piece, every piece its own round-capped line with the
    /// colour for its midpoint angle (opaque white-plate rings tolerate overlapping caps; icons are small so the
    /// per-segment cost is negligible).
    /// </summary>
    public static void StrokeGradientRim(DrawingContext dc, Geometry shape, Rect bounds, double thickness, Func<double, Color> ink)
    {
        var path = shape.GetFlattenedPathGeometry(0.05, ToleranceType.Absolute);
        double cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
        double hw = Math.Max(bounds.Width / 2, 1e-6), hh = Math.Max(bounds.Height / 2, 1e-6);
        foreach (var figure in path.Figures)
        {
            var points = new List<Point> { figure.StartPoint };
            foreach (var segment in figure.Segments)
            {
                if (segment is PolyLineSegment poly) points.AddRange(poly.Points);
                else if (segment is LineSegment line) points.Add(line.Point);
            }
            if (figure.IsClosed) points.Add(figure.StartPoint);

            double maxStep = Math.Max(0.75, thickness / 2);
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Point a = points[i], b = points[i + 1];
                if (a == b) continue;
                int steps = Math.Max(1, (int)Math.Ceiling((b - a).Length / maxStep));
                for (int k = 0; k < steps; k++)
                {
                    Point p = a + (b - a) * ((double)k / steps);
                    Point q = a + (b - a) * ((double)(k + 1) / steps);
                    double angle = PerimeterAngle((p.X + q.X) / 2, (p.Y + q.Y) / 2, cx, cy, hw, hh);
                    dc.DrawLine(Pen(RoundPens, ink(angle), thickness, round: true), p, q);
                }
            }
        }
    }

    /// <summary>
    /// Glass version for long outlines: the same measured curve and normalised angle, but consecutive segments of the
    /// same colour are merged into one polyline (flat caps, round joins). Drawing translucent hairlines as separate
    /// round-capped segments doubles the alpha wherever the caps overlap — on a 1286px-wide plate that showed up as a
    /// string of bright beads; merged runs share exact cross-sections instead and read as one continuous hairline.
    /// </summary>
    public static void StrokeGradientRing(DrawingContext dc, Geometry shape, Rect bounds, double thickness, Func<double, Color> ink,
        double tolerance, double maxStep)
    {
        var path = shape.GetFlattenedPathGeometry(tolerance, ToleranceType.Absolute);
        double cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
        double hw = Math.Max(bounds.Width / 2, 1e-6), hh = Math.Max(bounds.Height / 2, 1e-6);
        double step = Math.Max(0.75, maxStep);
        var run = new List<Point>();
        Color runInk = default;
        bool hasRun = false;

        void Flush()
        {
            if (hasRun && run.Count >= 2)
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(run[0], false, false);
                    ctx.PolyLineTo(run.GetRange(1, run.Count - 1), true, true);
                }
                geometry.Freeze();
                dc.DrawGeometry(null, Pen(FlatPens, runInk, thickness, round: false), geometry);
            }
            run.Clear();
            hasRun = false;
        }

        foreach (var figure in path.Figures)
        {
            var points = new List<Point> { figure.StartPoint };
            foreach (var segment in figure.Segments)
            {
                if (segment is PolyLineSegment poly) points.AddRange(poly.Points);
                else if (segment is LineSegment line) points.Add(line.Point);
            }
            if (figure.IsClosed) points.Add(figure.StartPoint);

            for (int i = 0; i + 1 < points.Count; i++)
            {
                Point a = points[i], b = points[i + 1];
                if (a == b) continue;
                int steps = Math.Max(1, (int)Math.Ceiling((b - a).Length / step));
                for (int k = 0; k < steps; k++)
                {
                    Point p = a + (b - a) * ((double)k / steps);
                    Point q = a + (b - a) * ((double)(k + 1) / steps);
                    Color color = ink(PerimeterAngle((p.X + q.X) / 2, (p.Y + q.Y) / 2, cx, cy, hw, hh));
                    if (!hasRun || color != runInk)
                    {
                        Flush();
                        runInk = color;
                        hasRun = true;
                        run.Add(p);
                    }
                    run.Add(q);
                }
            }
            Flush();
        }
    }

    static Pen Pen(ConcurrentDictionary<long, Pen> cache, Color color, double thickness, bool round)
    {
        long argb = ((long)color.A << 24) | ((long)color.R << 16) | ((long)color.G << 8) | color.B;
        long key = ((long)Math.Round(thickness * 100) << 32) | argb;
        return cache.GetOrAdd(key, _ =>
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, thickness)
            {
                StartLineCap = round ? PenLineCap.Round : PenLineCap.Flat,
                EndLineCap = round ? PenLineCap.Round : PenLineCap.Flat,
                LineJoin = PenLineJoin.Round,
            };
            pen.Freeze();
            return pen;
        });
    }
}

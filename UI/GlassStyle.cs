using System.Windows;
using System.Windows.Media;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// Single source of truth for the Dock plate, the music island and the Launchpad veil: one glass family,
/// tuned against real macOS Tahoe ("Liquid Glass") screenshots and the user's own rounds of feedback.
///
/// 玻璃只有一层（2026-12-19 用户定案："只保留这一层，动态的也换成这个"）：<see cref="GlassMaterial"/> 按帧交出一张
/// "玻璃底下那一块"的液态玻璃副本（<see cref="LiquidGlass"/>：很轻的模糊 + 边缘折射；背后在动时跟着重截），
/// 墨水层（五层玻璃画在一个分层窗口里）叠在副本上面。这一层只管"多厚"：
/// 墨水层的不透明度直接按"背后有多亮"自适应（<see cref="TintLevel"/>）——
/// Apple Liquid Glass 的 Regular 变体就是这样：模糊、亮度、tint 量随背后内容连续调整，色相不翻转。
///  - 深色：背后越亮墨水越厚（Dock 28% → 86%，岛 36% → 88%）。深色壁纸上就是用户定稿的近黑；
///    压在白窗口上时墨水加厚，板始终是近黑，白窗口只透上来一层柔光。起始档比 12-18 的 68%/71% 薄很多
///    （用户："再透一点""更清透一点""还是偏糊偏灰""深色模式的着色也浅一点"）——亮内容能从玻璃里透出来。
///  - 浅色：背后越亮墨水也越厚（Dock 30% → 50%，岛 50% → 52%），都是清透的近白冷调玻璃。
///    12-19 用户一路要求"更清透""不要这么灰知道吗""学学apple"：Dock 从冷灰 #828B98 提亮到近白 #DCE1E9
///    （墨水量 55% → 30%），岛从 68%/80% 降到 50%/52%（#F5F7FA），文档/壁纸的亮色透得出来、不再被灰底压住；
///    轮廓靠模糊、折射带、描边和柔和阴影立住（浅色投影峰值只有 5.5%，宽而淡）。
///
/// 平涂没有玻璃质感（用户 2026-12-18："这还有玻璃的质感吗"），所以墨水层叠层：纵向体渐变（上亮下暗）、
/// 顶部淡出的白色高光、底部内阴影，最外沿的描边改成**和图标同一套环形标尺/画法**（<see cref="Core.RimStroke"/>，
/// 2026-12-19 用户“灵动岛和 Dock 的描边参考最新的图标描边算法统一一下”）：沿 squircle 周长连续渐变
/// （左上最亮、左下最暗，按板的宽高比归一化，长边也走完整段渐变）；玻璃统一用对比更强的半透明白 key line
/// （深色 7%–44%、浅色 0%–40%），线宽比图标细、无倒角带；Dock 与灵动岛不再各配一组。
/// 所有 brush/pen 按主题 × 自适应档位冻结缓存，每档只建一次。
/// </summary>
internal static class GlassStyle
{
    /// <summary>柔和投影的到达距离（DIU）：板沿向外渐隐到 0；窗口四边按 ShadowExtent + ShadowDrop 留边。</summary>
    public const double ShadowExtent = 10;
    /// <summary>投影向下偏移（DIU，光从上方来）——和 macOS 一样主要压在板下方，两侧很淡。</summary>
    public const double ShadowDrop = 1.4;
    /// <summary>渐变步数：每步一条同心 squircle 细描边（宽 ShadowExtent/ShadowSteps），相邻 alpha 只差几级，看不出台阶。</summary>
    public const int ShadowSteps = 16;
    const double ShadowPeakDark = 0.36, ShadowPeakLight = 0.055;
    static readonly Pen[]?[] ShadowSets = new Pen[]?[2];

    /// <summary>自适应档位数：0 = 背后很暗（近黑壁纸），<see cref="TintSteps"/> = 背后是纯白。</summary>
    public const int TintSteps = 12;

    // 墨水层（体渐变）的不透明度：档位 0 → 档位 TintSteps。深浅两套都是背后越亮越厚，但厚法不同：
    // 深色是为了保住近黑与可读性，浅色是为了和白窗口拉得开。
    const double DockDarkAlpha = 0.28, DockDarkMaxAlpha = 0.86;
    const double IslandDarkAlpha = 0.36, IslandDarkMaxAlpha = 0.88;
    const double DockLightAlpha = 0.30, DockLightMaxAlpha = 0.50;
    const double IslandLightAlpha = 0.50, IslandLightMaxAlpha = 0.52;

    /// <summary>
    /// 背后的亮度（0–1，见 <see cref="BackdropLuma"/>）→ 自适应档位。档位 0 对应背后 ≤ 36（近黑壁纸），
    /// 满档对应背后 ≥ 219（白窗口）。
    /// </summary>
    public static int TintLevel(double backdropLuma) =>
        (int)Math.Round(Math.Clamp((backdropLuma - 0.14) / (0.86 - 0.14), 0, 1) * TintSteps);

    /// <summary>截屏采到的背后平均色（0–255）的加权亮度（0–1）。模糊底座不改平均亮度，这就是墨水底下的亮度。</summary>
    public static double BackdropLuma(double r, double g, double b) => (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;

    /// <summary>某块玻璃在某个自适应档位下的体渐变不透明度。</summary>
    public static byte BodyAlpha(bool dark, bool island, int tint = 0)
    {
        double t = Math.Clamp(tint, 0, TintSteps) / (double)TintSteps;
        var (from, to) = (dark, island) switch
        {
            (true, false) => (DockDarkAlpha, DockDarkMaxAlpha),
            (true, true) => (IslandDarkAlpha, IslandDarkMaxAlpha),
            (false, false) => (DockLightAlpha, DockLightMaxAlpha),
            _ => (IslandLightAlpha, IslandLightMaxAlpha),
        };
        return (byte)Math.Round((from + (to - from) * t) * 255);
    }

    // Base fills (the mid tone of each body gradient; also what the single-colour callers/tests look at).
    // Dark Dock: near-black glass #12131A at 28% — composite luminance ~5 over pure black, ~23 over the user's
    // near-black wallpaper (luma 24), ~189 over pure white; only ~2 luma above the island on dark backdrops, so
    // the two read as one material. Over a white window the ink thickens (86%) and the plate stays at ~53.
    // Light Dock (2026-12-19 “浅色模式不要这么灰知道吗 / 学学apple”): clear near-white glass #DCE1E9 at 30% — a
    // cool white tint that lifts bright backdrops instead of greying them (~67 over black, ~84 over that wallpaper,
    // ~246 over pure white); the outline comes from the rim, refraction band and soft shadow, not from grey ink.
    public static Color DockSurface(bool dark, int tint = 0) =>
        WithAlpha(DockMid(dark), BodyAlpha(dark, island: false, tint));

    // The island carries text, so in the dark it keeps the near-black ink of Apple's Dynamic Island and
    // in the light a cool grey capsule that keeps dark text legible.
    // Worst-case primary-text contrast over any flat backdrop: light: ink (#101114) on 50% #F5F7FA over black ≈
    // 4.55:1; dark: white on 94% ink over white ≈ 17:1.
    public static Color IslandSurface(bool dark, int tint = 0) =>
        WithAlpha(IslandMid(dark), BodyAlpha(dark, island: true, tint));

    // The Launchpad veil covers the whole work area over a frozen blurred copy of the screen (ScreenFrost),
    // so it is a dimmer over real content, not a sheet, and keeps its flat tints. Dark is a thicker, lighter
    // cool-dark surface so plain white 14 DIU labels stay readable even over a blurred white window (≈ 6.0:1).
    // Light is a cool light grey #D2D7E0 at 68% (dark ink ≈ 5.4:1 over pure black).
    public static Color LaunchpadVeil(bool dark) => dark
        ? Color.FromArgb(0xC0, 0x2E, 0x30, 0x38)
        : Color.FromArgb(0xAD, 0xD2, 0xD7, 0xE0);

    // 玻璃描边（2026-12-19 起）和 Dock 图标共用 Core/RimStroke 的同一套实测环形标尺与画法，Dock 和灵动岛、深浅两套
    // 都只按主题取色（不再各配一组）。但取色和图标的两套不同：图标的灰环是给不透明白板勾边的（208–237），
    // 放在透明玻璃上是一条实心亮线、看不出渐变；图标的弱 key line 在玻璃上又太淡。玻璃是半透明/深色底，
    // 所以统一用**更强对比的半透明白 key line**：左上最亮 → 左下几乎隐没（用户 2026-12-19 看了截图："观感是实线
    // 没任何渐变的感觉"）。RimInk 按周长角度取色（0°=右，90°=下，180°=左，270°=上）；DockRim / IslandRim 取最亮处（左上）。
    public const byte GlassKeyDarkLo = 0x12, GlassKeyDarkHi = 0x70;   // 7% → 44% 白（深色玻璃）
    public const byte GlassKeyLightLo = 0x00, GlassKeyLightHi = 0x66; // 0% → 40% 白（浅色玻璃）

    public static Color RimInk(bool dark, double angle)
    {
        double t = RimStroke.RimNorm(angle);
        byte alpha = dark
            ? (byte)Math.Round(GlassKeyDarkLo + (GlassKeyDarkHi - GlassKeyDarkLo) * t)
            : (byte)Math.Round(GlassKeyLightLo + (GlassKeyLightHi - GlassKeyLightLo) * t);
        return Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);
    }

    // 玻璃的描边比图标细一档（用户“太粗了”→“那个描边线 粗一丢丢”）：线宽按短边 max(0.70, 0.006×短边) DIU
    // （Dock 板厚 49 DIU → 0.70 DIU ≈ 1px @150%）；只有这一圈，不再叠加内沿白倒角带（那是一条均匀亮带，会把渐变吃掉）。
    const double GlassRimRatio = 0.006, GlassRimMin = 0.70;

    public static Color DockRim(bool dark) => RimInk(dark, 225);

    public static Color IslandRim(bool dark) => RimInk(dark, 225);

    /// <summary>
    /// One glass face: <see cref="Top"/>/<see cref="Bottom"/> are the vertical body gradient;
    /// <see cref="Sheen"/> (white, top) and <see cref="Shade"/> (black, bottom) are overlays that fall off toward
    /// the middle; the rim comes from <see cref="RimInk"/> (shared with the icons).
    /// </summary>
    internal readonly record struct GlassFace(
        Color Top, Color Bottom, Color Sheen, Color Shade);

    static Color Rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);

    static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    // Body colours (opaque; the alpha comes from BodyAlpha per tint level).
    static Color DockMid(bool dark) => dark ? Rgb(0x12, 0x13, 0x1A) : Rgb(0xDC, 0xE1, 0xE9);
    static Color IslandMid(bool dark) => dark ? Rgb(0x0D, 0x0E, 0x12) : Rgb(0xF5, 0xF7, 0xFA);

    /// <summary>Dock plate layers at tint level 0.</summary>
    internal static GlassFace DockFace(bool dark) => Face(dark, island: false, tint: 0);

    /// <summary>Music island layers at tint level 0.</summary>
    internal static GlassFace IslandFace(bool dark) => Face(dark, island: true, tint: 0);

    /// <summary>
    /// One glass face at an adaptive tint level: the body gradient takes the level's alpha, the sheen and
    /// shade are fixed per theme.
    /// </summary>
    internal static GlassFace Face(bool dark, bool island, int tint)
    {
        byte alpha = BodyAlpha(dark, island, tint);
        if (island)
        {
            // Dark: Dynamic Island black, top catching a little light (#17181E), bottom sunk (#07080B).
            // Light: near-white capsule, brighter top (#FAFBFD) falling to (#E7EAF0).
            return dark
                ? new(
                    Top: Color.FromArgb(alpha, 0x17, 0x18, 0x1E),
                    Bottom: Color.FromArgb(alpha, 0x07, 0x08, 0x0B),
                    Sheen: Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF),
                    Shade: Color.FromArgb(0x30, 0x00, 0x00, 0x00))
                : new(
                    Top: Color.FromArgb(alpha, 0xFA, 0xFB, 0xFD),
                    Bottom: Color.FromArgb(alpha, 0xE7, 0xEA, 0xF0),
                    Sheen: Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
                    Shade: Color.FromArgb(0x18, 0x00, 0x00, 0x00));
        }
        // Dark Dock: near-black glass in the island's family: top catches a little light (#181A21), bottom
        // sinks (#0B0C10); sheen kept close to the island's so the two feel unified.
        // Light Dock: clear near-white glass, brighter top (#E8ECF2) falling to (#CFD5DF).
        return dark
            ? new(
                Top: Color.FromArgb(alpha, 0x18, 0x1A, 0x21),
                Bottom: Color.FromArgb(alpha, 0x0B, 0x0C, 0x10),
                Sheen: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
                Shade: Color.FromArgb(0x1C, 0x00, 0x00, 0x00))
            : new(
                Top: Color.FromArgb(alpha, 0xE8, 0xEC, 0xF2),
                Bottom: Color.FromArgb(alpha, 0xCF, 0xD5, 0xDF),
                Sheen: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
                Shade: Color.FromArgb(0x18, 0x00, 0x00, 0x00));
    }

    /// <summary>
    /// 柔和投影：像 macOS 那样是整块板的模糊投影，略向下偏、向四周渐隐，没有硬边。
    /// 2026-12-19 之前用的是三条等 alpha 的粗描边（7 / 4.34 / 2.1 DIU）硬叠出来的，深色壁纸上看不见；
    /// 浅色玻璃变透、壁纸又亮之后，用户截图里露出三层同心弧线。现在改成 16 条同心细描边，alpha 按
    /// (1 − 距离/到达距离)² 从板沿向外单调降到 0，深色 36% 深、浅色 12% 淡。
    /// </summary>
    public static void PaintShadows(DrawingContext dc, Rect plate, double radius, bool dark)
    {
        var pens = ShadowSet(dark);
        var c = new Rect(plate.X, plate.Y + ShadowDrop, plate.Width, plate.Height);
        double step = ShadowExtent / ShadowSteps;
        for (int k = 0; k < ShadowSteps; k++)
        {
            if (ShadowAlpha(dark, k) == 0) continue;
            double d = (k + 0.5) * step;
            var layer = new Rect(c.X - d, c.Y - d, c.Width + d * 2, c.Height + d * 2);
            dc.DrawGeometry(null, pens[k], Squircle.Create(layer, Math.Max(0, radius + d)));
        }
    }

    /// <summary>第 <paramref name="step"/> 条投影描边的 alpha（0 = 最靠板沿，向外递减）。</summary>
    internal static byte ShadowAlpha(bool dark, int step)
    {
        double t = (step + 0.5) / ShadowSteps;
        double peak = dark ? ShadowPeakDark : ShadowPeakLight;
        return (byte)Math.Round(255 * peak * (1 - t) * (1 - t));
    }

    static Pen[] ShadowSet(bool dark)
    {
        int idx = dark ? 1 : 0;
        var set = ShadowSets[idx];
        if (set is not null) return set;
        double step = ShadowExtent / ShadowSteps;
        set = new Pen[ShadowSteps];
        for (int k = 0; k < ShadowSteps; k++)
        {
            var brush = new SolidColorBrush(Color.FromArgb(ShadowAlpha(dark, k), 0, 0, 0));
            brush.Freeze();
            var pen = new Pen(brush, step) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            set[k] = pen;
        }
        ShadowSets[idx] = set;
        return set;
    }

    static readonly GlassBrushSet?[] DockDarkSets = new GlassBrushSet?[TintSteps + 1];
    static readonly GlassBrushSet?[] DockLightSets = new GlassBrushSet?[TintSteps + 1];
    static readonly GlassBrushSet?[] IslandDarkSets = new GlassBrushSet?[TintSteps + 1];
    static readonly GlassBrushSet?[] IslandLightSets = new GlassBrushSet?[TintSteps + 1];

    static GlassBrushSet Set(bool dark, bool island, int tint)
    {
        var sets = island ? (dark ? IslandDarkSets : IslandLightSets) : (dark ? DockDarkSets : DockLightSets);
        int level = Math.Clamp(tint, 0, TintSteps);
        return sets[level] ??= new GlassBrushSet(Face(dark, island, level),
            island ? IslandSurface(dark, level) : DockSurface(dark, level), dark);
    }

    /// <summary>
    /// Draw one glass surface (body gradient, sheen, bottom shade, inner bevel, outer rim) in the given
    /// plate rectangle; <paramref name="tint"/> is the adaptive level (see <see cref="TintLevel"/>).
    /// </summary>
    public static void PaintGlass(DrawingContext dc, Rect plate, double radius, bool dark, bool island, bool rim = true, int tint = 0) =>
        Set(dark, island, tint).Paint(dc, plate, radius, rim);

    static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }

    static Brush Vertical(Color top, Color bottom)
    {
        var stops = new GradientStopCollection { new(top, 0), new(bottom, 1) };
        return Frozen(new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1)));
    }

    static Brush Vertical(Color top, double topOffset, Color bottom, double bottomOffset)
    {
        var stops = new GradientStopCollection { new(top, topOffset), new(bottom, bottomOffset) };
        return Frozen(new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1)));
    }

    static Brush FadeOut(Color color, double endOffset) =>
        Vertical(color, 0, Color.FromArgb(0, color.R, color.G, color.B), endOffset);

    static Brush FadeIn(Color color, double startOffset) =>
        Vertical(Color.FromArgb(0, color.R, color.G, color.B), startOffset, color, 1);

    sealed class GlassBrushSet
    {
        readonly Brush _body, _sheen, _shade;
        readonly bool _dark;

        public GlassBrushSet(GlassFace face, Color baseMid, bool dark)
        {
            _dark = dark;
            var stops = new GradientStopCollection { new(face.Top, 0), new(baseMid, 0.5), new(face.Bottom, 1) };
            _body = Frozen(new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1)));
            _sheen = FadeOut(face.Sheen, 0.46);
            _shade = FadeIn(face.Shade, 0.52);
        }

        public void Paint(DrawingContext dc, Rect plate, double radius, bool rim)
        {
            var body = Squircle.Create(plate, radius);
            dc.DrawGeometry(_body, null, body);
            dc.DrawGeometry(_sheen, null, body);
            dc.DrawGeometry(_shade, null, body);
            if (!rim) return;

            // 描边和图标同一套算法（Core/RimStroke 的环形标尺 + 按宽高比归一化的角度），但玻璃只用一圈细的
            // 半透明白 key line（左上最亮 → 左下隐没），比图标细，也没有内沿倒角带。
            double side = Math.Min(plate.Width, plate.Height);
            double rimWidth = Math.Max(GlassRimMin, side * GlassRimRatio);
            double half = rimWidth / 2;
            var rimRect = new Rect(plate.X + half, plate.Y + half,
                Math.Max(0, plate.Width - rimWidth), Math.Max(0, plate.Height - rimWidth));
            RimStroke.StrokeGradientRing(dc, Squircle.Create(rimRect, Math.Max(0, radius - half)), rimRect, rimWidth,
                angle => RimInk(_dark, angle), tolerance: 0.15, maxStep: 3.0);
        }
    }
}

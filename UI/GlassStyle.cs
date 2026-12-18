using System.Windows;
using System.Windows.Media;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// Single source of truth for the Dock plate, the music island and the Launchpad veil: one glass family,
/// tuned against real macOS Tahoe ("Liquid Glass") screenshots.
/// Measured Tahoe references: its dark Dock is a smoky translucent glass landing at about
/// 0.57 x backdrop + 26 in luminance (backdrop luma 14 → 34, 65 → 65, 140 → ~105); its light Dock is a
/// cool translucent grey/off-white, not pure white (measured plates stay well below white even over bright
/// wallpapers). In this app the user asked for the dark Dock and the music island to read as one material
/// (2026-12-18), so the dark Dock sits in the Dynamic Island's near-black family — only a small step
/// lighter than the island, separated from a near-black wallpaper by its glass layers rather than by a
/// grey fill. The light mode was later toned down twice from near-white (user, 2026-12-18: "太白了" /
/// "还是太白了"): the Dock is a cool grey glass (#8E96A3 @58%), the island a cool grey-white capsule
/// (#C4CAD3 @68%). The Launchpad veil is the thickest member: it carries plain 14 DIU labels with no
/// shadow, so in dark it stays a thicker, lighter cool-dark surface than the near-black Dock and in
/// light it keeps a cool light grey at 69%.
/// A flat tint alone reads as plastic (user, 2026-12-18: "这还有玻璃的质感吗"), so each painted glass
/// surface stacks the same five layers: a vertical body gradient (brighter top, darker bottom), a white
/// top sheen fading out by mid-height, a faint bottom inner shade, a 1px inner bevel highlight just
/// inside the edge, and an outer rim that is brighter on top than at the bottom. All layers are frozen
/// brushes/pens built once per theme.
/// </summary>
internal static class GlassStyle
{
    public const double ShadowBand = 7;
    // Wide/light outer band, medium middle, narrow/dark inner band: a soft falloff without BlurEffect.
    public static readonly double[] ShadowBands = [ShadowBand, ShadowBand * 0.62, ShadowBand * 0.3];
    public static readonly double[] ShadowAlphas = [0.32, 0.55, 1.0];
    public const double RimInset = 0.5;
    const double InnerRimInset = 1.25;

    // Per-surface alphas: the Dock is the most transparent, the island keeps enough body to carry text,
    // and the Launchpad veil keeps labels legible over the blurred screen. In dark mode the Dock and the
    // island now share the same near-black glass family (user, 2026-12-18: the lifted slate Dock clashed
    // with the island's black); only the Dock is a touch more transparent.
    const byte DockDarkAlpha = 0xAD;       // 68%
    const byte DockLightAlpha = 0x94;      // 58%
    const byte IslandDarkAlpha = 0xB6;     // 71%
    const byte IslandLightAlpha = 0xAD;    // 68%
    const byte LaunchpadDarkAlpha = 0xC0;  // 75%
    const byte LaunchpadLightAlpha = 0xB0; // 69%

    // Base fills (the mid tone of each body gradient; also what the single-colour callers/tests look at).
    // Dark Dock: near-black glass #12131A at 68%, the island's family one small step lighter (the island
    // ink is #0D0E12): composite luminance ~13 over pure black, ~20 over a near-black (20) backdrop,
    // ~58 over a mid-bright (140) backdrop, ~95 over pure white — only ~3-4 luma above the island on
    // dark backdrops, so the two read as one material, while the five glass layers (not a grey fill)
    // keep the plate legible against the wallpaper. The plate carries icons, not text.
    // Light Dock: cool grey glass #8E96A3 at 58%. Composite luminance: ~87 over black, ~145 over mid
    // grey, ~194 over pure white — a grey glass plate that stays clearly below white on bright desktops
    // (the user said the earlier lighter values were still "太白", 2026-12-18).
    public static Color DockSurface(bool dark) => dark
        ? Color.FromArgb(DockDarkAlpha, 0x12, 0x13, 0x1A)
        : Color.FromArgb(DockLightAlpha, 0x8E, 0x96, 0xA3);

    // The island carries text, so in the dark it keeps the near-black ink of Apple's Dynamic Island and
    // in the light a cool grey-white capsule (not pure white — same "too white" correction). Worst-case
    // primary-text contrast over any flat backdrop: light: ink on 68% #C4CAD3 over black ≈ 4.8:1;
    // dark: white on 71% ink over white ≈ 7.7:1.
    public static Color IslandSurface(bool dark) => dark
        ? Color.FromArgb(IslandDarkAlpha, 0x0D, 0x0E, 0x12)
        : Color.FromArgb(IslandLightAlpha, 0xC4, 0xCA, 0xD3);

    // The Launchpad veil covers the whole work area over a frozen blurred copy of the screen (ScreenFrost),
    // so it is a dimmer over real content, not a sheet. Dark is a thicker, lighter cool-dark surface so
    // plain white 14 DIU labels stay readable even over a blurred white window (≈ 6.0:1). Light is a cool
    // light grey #D4D8E1 at 69% (dark ink ≈ 5.6:1 over pure black), toned down from near-white for the
    // same reason as the light glass.
    public static Color LaunchpadVeil(bool dark) => dark
        ? Color.FromArgb(LaunchpadDarkAlpha, 0x2E, 0x30, 0x38)
        : Color.FromArgb(LaunchpadLightAlpha, 0xD4, 0xD8, 0xE1);

    // Rim colours (top edge of the outer rim pen; the pen fades from RimTop at the top to RimBottom at the
    // bottom). Dark Dock rim is a white highlight; the light Dock carries a brighter top rim so the
    // highlight still reads on the cool grey plate, while the island's rim is subtler.
    public static Color DockRim(bool dark) => DockFace(dark).RimTop;

    public static Color IslandRim(bool dark) => IslandFace(dark).RimTop;

    /// <summary>
    /// The five-layer recipe of one glass face. <see cref="Top"/>/<see cref="Bottom"/> are the vertical
    /// body gradient; <see cref="Sheen"/> (white, top) and <see cref="Shade"/> (black, bottom) are overlays
    /// that fall off toward the middle; the inner pair is the 1px bevel just inside the edge; the outer
    /// pair is the 1px glass rim.
    /// </summary>
    internal readonly record struct GlassFace(
        Color Top, Color Bottom, Color Sheen, Color Shade,
        Color InnerRimTop, Color InnerRimBottom, Color RimTop, Color RimBottom);

    /// <summary>Dock plate layers.</summary>
    internal static GlassFace DockFace(bool dark) => dark
        // Near-black glass in the island's family: top catches a little light (#181A21), bottom sinks
        // (#0B0C10), same 68% body alpha; sheen/rim kept close to the island's so the two feel unified.
        ? new(
            Top: Color.FromArgb(DockDarkAlpha, 0x18, 0x1A, 0x21),
            Bottom: Color.FromArgb(DockDarkAlpha, 0x0B, 0x0C, 0x10),
            Sheen: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
            Shade: Color.FromArgb(0x1C, 0x00, 0x00, 0x00),
            InnerRimTop: Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF),
            InnerRimBottom: Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF),
            RimTop: Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF),
            RimBottom: Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
        // Cool grey glass: a brighter top (#9EA6B3) falling to (#7D8694), at the same 58% alpha —
        // clearly grey glass rather than a white sheet.
        : new(
            Top: Color.FromArgb(DockLightAlpha, 0x9E, 0xA6, 0xB3),
            Bottom: Color.FromArgb(DockLightAlpha, 0x7D, 0x86, 0x94),
            Sheen: Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF),
            Shade: Color.FromArgb(0x18, 0x00, 0x00, 0x00),
            InnerRimTop: Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF),
            InnerRimBottom: Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF),
            RimTop: Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF),
            RimBottom: Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));

    /// <summary>Music island layers: same five-layer glass, thicker and darker (dark) / whiter (light).</summary>
    internal static GlassFace IslandFace(bool dark) => dark
        ? new(
            Top: Color.FromArgb(IslandDarkAlpha, 0x17, 0x18, 0x1E),
            Bottom: Color.FromArgb(IslandDarkAlpha, 0x07, 0x08, 0x0B),
            Sheen: Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF),
            Shade: Color.FromArgb(0x30, 0x00, 0x00, 0x00),
            InnerRimTop: Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF),
            InnerRimBottom: Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF),
            RimTop: Color.FromArgb(0x6B, 0xFF, 0xFF, 0xFF),
            RimBottom: Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))
        : new(
            Top: Color.FromArgb(IslandLightAlpha, 0xD4, 0xD8, 0xE0),
            Bottom: Color.FromArgb(IslandLightAlpha, 0xB0, 0xB6, 0xC0),
            Sheen: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
            Shade: Color.FromArgb(0x18, 0x00, 0x00, 0x00),
            InnerRimTop: Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF),
            InnerRimBottom: Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF),
            RimTop: Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF),
            RimBottom: Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    public static Color Shadow(bool dark, int layer)
    {
        double baseAlpha = dark ? 0x4A : 0x18;
        int alpha = (int)Math.Round(baseAlpha * ShadowAlphas[layer]);
        return Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 0, 0, 0);
    }

    static readonly GlassBrushSet DockDarkSet = new(DockFace(true), DockSurface(true));
    static readonly GlassBrushSet DockLightSet = new(DockFace(false), DockSurface(false));
    static readonly GlassBrushSet IslandDarkSet = new(IslandFace(true), IslandSurface(true));
    static readonly GlassBrushSet IslandLightSet = new(IslandFace(false), IslandSurface(false));

    /// <summary>Draw one glass surface (body gradient, sheen, bottom shade, inner bevel, outer rim) in the given plate rectangle.</summary>
    public static void PaintGlass(DrawingContext dc, Rect plate, double radius, bool dark, bool island, bool rim = true)
    {
        var set = island
            ? (dark ? IslandDarkSet : IslandLightSet)
            : (dark ? DockDarkSet : DockLightSet);
        set.Paint(dc, plate, radius, rim);
    }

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
        readonly Pen _innerRim, _outerRim;

        public GlassBrushSet(GlassFace face, Color baseMid)
        {
            var stops = new GradientStopCollection { new(face.Top, 0), new(baseMid, 0.5), new(face.Bottom, 1) };
            _body = Frozen(new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1)));
            _sheen = FadeOut(face.Sheen, 0.46);
            _shade = FadeIn(face.Shade, 0.52);
            _innerRim = new Pen(Vertical(face.InnerRimTop, face.InnerRimBottom), 1) { LineJoin = PenLineJoin.Round };
            _innerRim.Freeze();
            _outerRim = new Pen(Vertical(face.RimTop, face.RimBottom), 1) { LineJoin = PenLineJoin.Round };
            _outerRim.Freeze();
        }

        public void Paint(DrawingContext dc, Rect plate, double radius, bool rim)
        {
            var body = Squircle.Create(plate, radius);
            dc.DrawGeometry(_body, null, body);
            dc.DrawGeometry(_sheen, null, body);
            dc.DrawGeometry(_shade, null, body);
            if (!rim) return;

            var innerRect = new Rect(plate.X + InnerRimInset, plate.Y + InnerRimInset,
                Math.Max(0, plate.Width - InnerRimInset * 2), Math.Max(0, plate.Height - InnerRimInset * 2));
            dc.DrawGeometry(null, _innerRim, Squircle.Create(innerRect, Math.Max(0, radius - InnerRimInset)));

            var rimRect = new Rect(plate.X + RimInset, plate.Y + RimInset,
                Math.Max(0, plate.Width - RimInset * 2), Math.Max(0, plate.Height - RimInset * 2));
            dc.DrawGeometry(null, _outerRim, Squircle.Create(rimRect, Math.Max(0, radius - RimInset)));
        }
    }
}

using System.Windows.Media;

namespace MacDock.UI;

/// <summary>
/// Single source of truth for Dock and music island: one regular, text-legible glass surface.
/// Following Apple HIG Materials, text/control-rich surfaces use the thicker "regular" variant rather
/// than an almost-clear material that gambles on the backdrop. Both surfaces fill with exactly this
/// colour — there is no separate stronger island veil, so their material reads as one family on any
/// wallpaper or app window.
/// </summary>
internal static class GlassStyle
{
    public const double ShadowBand = 7;
    // Wide/light outer band, medium middle, narrow/dark inner band: a soft falloff without BlurEffect.
    public static readonly double[] ShadowBands = [ShadowBand, ShadowBand * 0.62, ShadowBand * 0.3];
    public static readonly double[] ShadowAlphas = [0.32, 0.55, 1.0];
    public const double RimInset = 0.5;

    // Regular frosted fill: light 69% white / dark 71% ink. One layer used identically by both.
    // Worst-case primary-text contrast over any flat backdrop:
    // light: ink on 69% white over black ≈ 9.5:1; dark: white on 71% ink over white ≈ 7:1.
    // The remaining ~30% lets the changing backdrop and its colour read through on both surfaces.
    public static Color Surface(bool dark) => dark
        ? Color.FromArgb(0xB6, 0x0D, 0x0E, 0x12)
        : Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF);

    public static Color Rim(bool dark) => Color.FromArgb(dark ? (byte)0x3C : (byte)0x50, 0xFF, 0xFF, 0xFF);

    public static Color Shadow(bool dark, int layer)
    {
        double baseAlpha = dark ? 0x4A : 0x18;
        int alpha = (int)Math.Round(baseAlpha * ShadowAlphas[layer]);
        return Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 0, 0, 0);
    }

}

using System.Windows.Media;

namespace MacDock.UI;

/// <summary>
/// Single source of truth for the Dock's glass material. Both the Dock's BackdropWindow and the
/// music island draw their tint, continuous-corner rim and three shadow bands from these values.
/// </summary>
internal static class GlassStyle
{
    public const double ShadowBand = 7;
    // Wide/light outer band, medium middle, narrow/dark inner band: a soft falloff without BlurEffect.
    public static readonly double[] ShadowBands = [ShadowBand, ShadowBand * 0.62, ShadowBand * 0.3];
    public static readonly double[] ShadowAlphas = [0.32, 0.55, 1.0];
    public const double RimInset = 0.5;

    public static Color Tint(bool dark) => dark
        ? Color.FromArgb(0x38, 0x08, 0x08, 0x0C)
        : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

    public static Color Rim(bool dark) => Color.FromArgb(dark ? (byte)0x3C : (byte)0x50, 0xFF, 0xFF, 0xFF);

    public static Color Shadow(bool dark, int layer)
    {
        double baseAlpha = dark ? 0x4A : 0x18;
        int alpha = (int)Math.Round(baseAlpha * ShadowAlphas[layer]);
        return Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 0, 0, 0);
    }

    /// <summary>Island-only content veil inside the same translucent glass; keeps text readable over busy windows.</summary>
    public static Color Veil(bool dark) => dark
        ? Color.FromArgb(0xCC, 0x0D, 0x0E, 0x12)
        : Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF);
}

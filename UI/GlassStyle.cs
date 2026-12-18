using System.Windows.Media;

namespace MacDock.UI;

/// <summary>
/// Single source of truth for the Dock plate and the music island: one regular, text-legible glass family.
/// Following Apple HIG Materials, text/control-rich surfaces use the thicker "regular" variant rather
/// than an almost-clear material that gambles on the backdrop.
/// In the light appearance both surfaces fill with exactly the same translucent white, so their material
/// reads as one family on any wallpaper or app window. In the dark appearance they split the way Apple's
/// own do: the Dock plate is a slate regular glass that stays lighter than what is behind it (HIG
/// Materials: regular glass "adjusts the luminosity of background content"; WWDC25: it has to remain
/// "easily discernible"), while the island keeps the Dynamic Island's black and leans on its rim as the
/// "key line" that HIG Live Activities describes for separating it from dark content.
/// </summary>
internal static class GlassStyle
{
    public const double ShadowBand = 7;
    // Wide/light outer band, medium middle, narrow/dark inner band: a soft falloff without BlurEffect.
    public static readonly double[] ShadowBands = [ShadowBand, ShadowBand * 0.62, ShadowBand * 0.3];
    public static readonly double[] ShadowAlphas = [0.32, 0.55, 1.0];
    public const double RimInset = 0.5;

    // Both fills share one alpha: ~71% leaves the backdrop and its colour reading through, and fixes the
    // luminance of the composite at ~0.29 x backdrop + 0.71 x ink. (Regular dark glass on macOS Tahoe
    // measures 0.3-0.45 x backdrop + 50-70; the slope already matched, only the ink was too dark.)
    const byte DarkAlpha = 0xB6;
    const byte LightAlpha = 0xB0;

    // Regular fill: light 69% white / dark 71% slate #40424A. Over a near-black wallpaper the plate lands
    // at luminance ~48/255 — the level of macOS Tahoe's darkest Dock setting ("Reduce transparency"
    // measures 40-50; its default glass lifts a near-black backdrop to ~80). The plate carries icons,
    // not text.
    public static Color DockSurface(bool dark) => dark
        ? Color.FromArgb(DarkAlpha, 0x40, 0x42, 0x4A)
        : Color.FromArgb(LightAlpha, 0xFF, 0xFF, 0xFF);

    // The island carries text, so in the dark it keeps the near-black ink of Apple's Dynamic Island.
    // Worst-case primary-text contrast over any flat backdrop:
    // light: ink on 69% white over black ≈ 9.5:1; dark: white on 71% ink over white ≈ 7:1.
    // The remaining ~30% lets the changing backdrop and its colour read through.
    public static Color IslandSurface(bool dark) => dark
        ? Color.FromArgb(DarkAlpha, 0x0D, 0x0E, 0x12)
        : Color.FromArgb(LightAlpha, 0xFF, 0xFF, 0xFF);

    // Rims are white in both appearances (the reflection on the glass edge). The dark Dock rim rises with
    // its lighter fill so it still reads as a highlight: over a near-black backdrop 0x57 lands at ~87
    // against the ~48 plate, where the island's 0x3C sits at ~60 against its ~10 fill.
    public static Color DockRim(bool dark) => Color.FromArgb(dark ? (byte)0x57 : (byte)0x50, 0xFF, 0xFF, 0xFF);

    public static Color IslandRim(bool dark) => Color.FromArgb(dark ? (byte)0x3C : (byte)0x50, 0xFF, 0xFF, 0xFF);

    public static Color Shadow(bool dark, int layer)
    {
        double baseAlpha = dark ? 0x4A : 0x18;
        int alpha = (int)Math.Round(baseAlpha * ShadowAlphas[layer]);
        return Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 0, 0, 0);
    }

}

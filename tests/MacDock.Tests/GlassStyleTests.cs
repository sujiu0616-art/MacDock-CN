using System.Windows.Media;
using MacDock.UI;

namespace MacDock.Tests;

/// <summary>Dock 板与音乐岛的玻璃取色：浅色下两者是同一层白；深色下按 Apple 的做法分开——板是比背景亮的板岩灰，岛保持灵动岛的近黑。</summary>
public class GlassStyleTests
{
    /// <summary>把一层半透明墨水压在纯色背景上得到的合成色。</summary>
    static Color Composite(Color ink, byte backdrop)
    {
        double a = ink.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(ink.R * a + backdrop * (1 - a)),
            (byte)Math.Round(ink.G * a + backdrop * (1 - a)),
            (byte)Math.Round(ink.B * a + backdrop * (1 - a)));
    }

    /// <summary>0–255 的加权亮度，用来和截图里量到的像素值对比。</summary>
    static double Luma(Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;

    /// <summary>WCAG 相对亮度（线性化 sRGB），用来算文字对比度。</summary>
    static double RelativeLuminance(Color c)
    {
        static double Channel(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    [Fact]
    public void Light_appearance_fills_both_surfaces_with_the_same_white()
    {
        Assert.Equal(GlassStyle.DockSurface(false), GlassStyle.IslandSurface(false));
        Assert.Equal(GlassStyle.DockRim(false), GlassStyle.IslandRim(false));
    }

    [Fact]
    public void Dark_dock_plate_stays_discernible_over_a_near_black_backdrop()
    {
        // macOS Tahoe 深色 Dock 实测：最暗档（Reduce transparency）亮度 40–50，默认玻璃把近黑背景抬到约 80。
        var ink = GlassStyle.DockSurface(true);
        Assert.InRange(Luma(Composite(ink, 0)), 40, 60);
    }

    [Fact]
    public void Dark_island_keeps_the_dynamic_island_black()
    {
        var ink = GlassStyle.IslandSurface(true);
        Assert.Equal(GlassStyle.DockSurface(true).A, ink.A);
        Assert.True(Luma(Composite(ink, 0)) < 20, "灵动岛应当保持 Apple 灵动岛的近黑，而不是跟着板子一起变灰");
    }

    [Fact]
    public void Dark_island_keeps_white_text_legible_over_a_white_backdrop()
    {
        // 白字最差情形：岛正好压在一块纯白上。HIG Dark Mode 要求前景/背景对比不低于 4.5:1。
        double overWhite = RelativeLuminance(Composite(GlassStyle.IslandSurface(true), 255));
        double contrast = 1.05 / (overWhite + 0.05);
        Assert.True(contrast >= 4.5, $"白字对比度只有 {contrast:F1}:1");
    }

    [Fact]
    public void Dark_rims_read_as_a_highlight_on_their_fill()
    {
        double dockRim = Luma(Composite(GlassStyle.DockRim(true), 0));
        double dockFill = Luma(Composite(GlassStyle.DockSurface(true), 0));
        double islandRim = Luma(Composite(GlassStyle.IslandRim(true), 0));
        double islandFill = Luma(Composite(GlassStyle.IslandSurface(true), 0));
        Assert.True(dockRim >= 1.5 * dockFill, "板子提亮后描边要跟着提，否则高光会被板子吃掉");
        Assert.True(islandRim >= 3 * islandFill);
    }
}

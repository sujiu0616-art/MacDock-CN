using System.Windows.Media;
using MacDock.UI;

namespace MacDock.Tests;

/// <summary>
/// Dock 板、音乐岛与启动台磨砂的玻璃取色，对照 macOS Tahoe 实拍：
/// 深色 Dock 是高透光烟熏板岩（压近黑会抬一截、压亮背景会透出来），岛保持灵动岛近黑；
/// 浅色 Dock 是冷调浅灰玻璃（在亮壁纸上仍能和背景分开），不是 69% 纯白。
/// </summary>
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
    public void Dock_and_island_are_one_cool_family_at_different_thickness()
    {
        // 深色：两边都是冷调墨水（B > G > R），Dock 比岛亮且更透明——岛是灵动岛的黑，Dock 是烟熏玻璃。
        var dockDark = GlassStyle.DockSurface(true);
        var islandDark = GlassStyle.IslandSurface(true);
        Assert.True(dockDark.B > dockDark.G && dockDark.G > dockDark.R);
        Assert.True(islandDark.B > islandDark.G && islandDark.G > islandDark.R);
        Assert.True(Luma(dockDark) > Luma(islandDark));
        Assert.True(dockDark.A < islandDark.A, "Dock 玻璃应当比灵动岛更透，让壁纸颜色透出来");
        // 浅色：岛是冷调灰白胶囊，Dock 是更灰的冷调浅灰玻璃；都不是纯白（“浅色模式太白了”的修正）。
        var islandLight = GlassStyle.IslandSurface(false);
        Assert.True(islandLight.B > islandLight.G && islandLight.G > islandLight.R);
        Assert.True(Luma(islandLight) > 190 && Luma(islandLight) < 235, "浅色岛应当是冷灰白，不是纯白");
        var dockLight = GlassStyle.DockSurface(false);
        Assert.True(dockLight.B > dockLight.G && dockLight.G > dockLight.R);
        Assert.True(Luma(dockLight) > 125 && Luma(dockLight) < 155, "浅色 Dock 应当是透一点的冷灰玻璃，不是白板");
        Assert.True(Luma(islandLight) > 195 && Luma(islandLight) < 220, "浅色岛保持冷灰，但字要读得清");
        Assert.True(Luma(islandLight) > Luma(dockLight), "岛比板亮一档（文字面），但不能是两块纯白");
    }

    [Fact]
    public void Dark_dock_matches_the_island_near_black_family()
    {
        // 用户 2026-12-18：深色下 Dock 和灵动岛反差太大、不统一。Dock 回到岛同一档近黑玻璃，
        // 只比岛略亮 3–4 级；区分靠五层玻璃高光/渐变和外沿，不再靠一块灰底色。
        var ink = GlassStyle.DockSurface(true);
        var island = GlassStyle.IslandSurface(true);
        Assert.InRange(Luma(Composite(ink, 0)), 10, 20);
        Assert.InRange(Luma(Composite(ink, 20)), 16, 25);
        Assert.InRange(Luma(Composite(ink, 255)), 80, 110);
        double gapDark = Luma(Composite(ink, 20)) - Luma(Composite(island, 20));
        Assert.InRange(gapDark, 1, 8);
        Assert.True(Luma(Composite(ink, 255)) - Luma(Composite(island, 255)) <= 15,
            "亮背景上也不能和灵动岛拉开太大反差");
        Assert.True(Luma(Composite(ink, 255)) - Luma(Composite(ink, 0)) >= 65,
            "Dock 玻璃要透光：亮壁纸/亮窗口能透出来，而不是被压成一块实板");
    }

    [Fact]
    public void Dark_island_keeps_the_dynamic_island_black()
    {
        var ink = GlassStyle.IslandSurface(true);
        Assert.True(Luma(Composite(ink, 0)) < 20, "灵动岛应当保持 Apple 灵动岛的近黑，而不是跟着板子一起变灰");
        Assert.True(Luma(Composite(ink, 20)) < Luma(Composite(GlassStyle.DockSurface(true), 20)) + 1,
            "灵动岛仍然是最深的那一块，Dock 只能比它略亮一档");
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

    [Fact]
    public void Light_dock_plate_stays_a_visible_glass_on_both_black_and_white_backdrops()
    {
        // 浅色 Dock：冷灰玻璃，55% 不透明度（45% 透出背景）——暗壁纸上约 75-82，白底上约 190，
        // 比纯白低 ~65 级；比烟灰亮一档但不回到白板。
        var ink = GlassStyle.DockSurface(false);
        Assert.InRange(Luma(Composite(ink, 0)), 65, 90);
        Assert.InRange(Luma(Composite(ink, 255)), 180, 200);
        Assert.True(255 - Luma(Composite(ink, 255)) >= 55, "压在纯白窗口上也要读得出是一块板");
        // 仍要透光：半透明墨水必须真的给背景留出可观比例（alpha ≤ 60%）。
        Assert.True(ink.A <= 0x9A, $"浅色板的透光率不够：alpha=0x{ink.A:X2}");
    }

    [Fact]
    public void Light_island_keeps_ink_text_legible_over_a_black_backdrop()
    {
        // 浅色岛仍是文字面：冷灰白胶囊压在最黑的背景上，深色文字对比也要 ≥4.5:1。
        double overBlack = RelativeLuminance(Composite(GlassStyle.IslandSurface(false), 0));
        double ink = RelativeLuminance(Color.FromRgb(0x1D, 0x1D, 0x1F));
        double contrast = (overBlack + 0.05) / (ink + 0.05);
        Assert.True(contrast >= 4.5, $"浅色岛深字对比度只有 {contrast:F1}:1");
    }

    [Fact]
    public void Light_dock_rim_reads_as_a_white_highlight_on_the_cool_grey_plate()
    {
        double plate = Luma(Composite(GlassStyle.DockSurface(false), 230));
        var rimOverPlate = Composite(GlassStyle.DockRim(false), (byte)Math.Round(plate));
        Assert.True(Luma(rimOverPlate) >= plate + 10, $"浅色板的描边要高光：{Luma(rimOverPlate):F1} vs {plate:F1}");
        Assert.True(GlassStyle.DockRim(false).A > GlassStyle.IslandRim(false).A, "浅色板是灰的，描边要比岛的白 rim 更实");
    }

    [Fact]
    public void Dark_launchpad_veil_is_a_thicker_cool_dark_surface()
    {
        var veil = GlassStyle.LaunchpadVeil(true);
        // 启动台是全屏文字底：同为冷调（B > G > R），但比近黑 Dock 更厚更亮，才压得住模糊桌面又托得住白字。
        Assert.True(veil.B > veil.G && veil.G > veil.R);
        Assert.True(Luma(veil) > Luma(GlassStyle.DockSurface(true)));
        Assert.InRange(Luma(Composite(veil, 0)), 30, 50);
    }

    [Fact]
    public void Dark_launchpad_keeps_white_labels_legible_over_a_white_backdrop()
    {
        // 图标名字是 14 DIU 无阴影的纯文字，最差情形是背后一整块白窗口被糊在磨砂里。
        double overWhite = RelativeLuminance(Composite(GlassStyle.LaunchpadVeil(true), 255));
        double contrast = 1.05 / (overWhite + 0.05);
        Assert.True(contrast >= 4.5, $"白字对比度只有 {contrast:F1}:1");
    }

    [Fact]
    public void Glass_faces_stack_depth_layers_in_both_themes()
    {
        foreach (bool dark in new[] { true, false })
        {
            var dock = GlassStyle.DockFace(dark);
            string theme = dark ? "深色" : "浅色";
            // 平涂没有玻璃质感：体渐变（上亮下暗）+ 顶部高光 + 底部内阴影 + 内沿高光上亮下弱 + 外沿上亮下弱。
            Assert.True(Luma(dock.Top) > Luma(dock.Bottom), $"{theme} Dock 玻璃体应当上亮下暗");
            Assert.True(dock.Sheen.A > 0x10, $"{theme} Dock 顶部要有高光");
            Assert.True(dock.Shade.A > 0, $"{theme} Dock 底部要有内阴影");
            Assert.True(dock.InnerRimTop.A > dock.InnerRimBottom.A, $"{theme} Dock 内沿倒角应当上亮下弱");
            Assert.True(dock.RimTop.A > dock.RimBottom.A, $"{theme} Dock 外沿高光应当上亮下弱");
            Assert.True(dock.Sheen.A > dock.Shade.A, $"{theme} 顶部主光要强于底部内阴影");

            var island = GlassStyle.IslandFace(dark);
            Assert.True(Luma(island.Top) > Luma(island.Bottom), $"{theme} 灵动岛玻璃体应当上亮下暗");
            Assert.True(island.Sheen.A > 0 && island.Shade.A > 0, $"{theme} 灵动岛也要有高光和内阴影");
            Assert.True(island.RimTop.A > island.RimBottom.A, $"{theme} 灵动岛外沿高光上亮下弱");
        }
    }

    [Fact]
    public void Light_launchpad_veil_stays_light_and_keeps_ink_labels_legible_over_black()
    {
        var veil = GlassStyle.LaunchpadVeil(false);
        Assert.True(Luma(veil) > 200, "浅色启动台磨砂应当是一层冷白，不是灰板");
        // LaunchpadWindow.LightText (#1D1D1F)
        double ink = RelativeLuminance(Color.FromRgb(0x1D, 0x1D, 0x1F));
        double overBlack = RelativeLuminance(Composite(veil, 0));
        double contrast = (overBlack + 0.05) / (ink + 0.05);
        Assert.True(contrast >= 4.5, $"深字对比度只有 {contrast:F1}:1");
    }
}

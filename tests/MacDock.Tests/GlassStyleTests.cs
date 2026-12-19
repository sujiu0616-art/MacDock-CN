using System.Windows.Media;
using MacDock.Core;
using MacDock.UI;

namespace MacDock.Tests;

/// <summary>
/// Dock 板与音乐岛的玻璃取色。2026-12-18 起每块玻璃都是"实时模糊底座 + 墨水层"两层：底座是系统合成器的
/// 纯模糊（不改一片区域的平均亮度），所以这里的"合成色"就是墨水压在纯色背景上的结果，用来和截图里量到的
/// 像素值对比。深色是灵动岛那一档近黑，浅色是冷灰烟色玻璃（用户定稿）；背后越亮墨水越厚（自适应档位）。
/// </summary>
public class GlassStyleTests
{
    /// <summary>把一层半透明墨水压在纯色背景上得到的合成色。</summary>
    static Color Composite(Color ink, byte backdrop) => Composite(ink, Color.FromRgb(backdrop, backdrop, backdrop));

    static Color Composite(Color ink, Color backdrop)
    {
        double a = ink.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(ink.R * a + backdrop.R * (1 - a)),
            (byte)Math.Round(ink.G * a + backdrop.G * (1 - a)),
            (byte)Math.Round(ink.B * a + backdrop.B * (1 - a)));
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

    /// <summary>用户这台机器的壁纸在 Dock 那一条上的实测亮度（2026-12-18 截屏均值 luma 24.5）。</summary>
    const byte Wallpaper = 24;

    [Fact]
    public void Dock_and_island_are_one_cool_family_at_different_thickness()
    {
        // 深色：两边都是冷调墨水（B > G > R），Dock 比岛亮且更透明——岛是灵动岛的黑，Dock 是烟熏玻璃。
        var dockDark = GlassStyle.DockSurface(true);
        var islandDark = GlassStyle.IslandSurface(true);
        Assert.True(dockDark.B > dockDark.G && dockDark.G > dockDark.R);
        Assert.True(islandDark.B > islandDark.G && islandDark.G > islandDark.R);
        Assert.True(Luma(dockDark) > Luma(islandDark));
        Assert.True(dockDark.A < islandDark.A, "Dock 玻璃应当比灵动岛更透，让模糊透出来");
        // 浅色：岛和板都是冷调近白玻璃（透明底靠描边/阴影立轮廓），不再是中灰板。
        var islandLight = GlassStyle.IslandSurface(false);
        Assert.True(islandLight.B > islandLight.G && islandLight.G > islandLight.R);
        Assert.True(Luma(islandLight) > 190 && Luma(islandLight) < 252, "浅色岛应当是冷灰白，不是纯白");
        var dockLight = GlassStyle.DockSurface(false);
        Assert.True(dockLight.B > dockLight.G && dockLight.G > dockLight.R);
        Assert.True(Luma(dockLight) > 205 && Luma(dockLight) < 235, "浅色 Dock 应当是清透的近白冷调玻璃，不要灰板");
        Assert.True(Luma(islandLight) > 200 && Luma(islandLight) < 252, "浅色岛保持冷灰白，但字要读得清");
        Assert.True(Luma(islandLight) > Luma(dockLight), "岛比板亮一档（文字面），但不能是两块纯白");
    }

    [Fact]
    public void Ink_over_the_blur_reproduces_the_approved_tones_on_a_near_black_wallpaper()
    {
        // 用户在深色壁纸上一轮一轮定下来的亮度：深色 Dock ~22、岛 ~20；浅色 12-19 按用户“灰色太重”“更清透”“不要这么灰”
        // Dock 从 55% 调薄到 30% 并把色调从冷灰 #828B98 提亮到近白 #DCE1E9，落在这张壁纸上约 84；浅色岛 50%（#F5F7FA）约 136。
        // 模糊底座不改平均亮度，换成"底座 + 墨水"之后，在那张壁纸（luma 24）上必须落回同一档。
        Assert.InRange(Luma(Composite(GlassStyle.DockSurface(true), Wallpaper)), 18, 24);
        Assert.InRange(Luma(Composite(GlassStyle.IslandSurface(true), Wallpaper)), 13, 21);
        Assert.InRange(Luma(Composite(GlassStyle.DockSurface(false), Wallpaper)), 78, 88);
        Assert.InRange(Luma(Composite(GlassStyle.IslandSurface(false), Wallpaper)), 130, 140);
    }

    [Fact]
    public void Dark_dock_matches_the_island_near_black_family()
    {
        // 用户 2026-12-18：深色下 Dock 和灵动岛反差太大、不统一。Dock 回到岛同一档近黑玻璃，
        // 只比岛略亮 3–4 级；区分靠五层玻璃高光/渐变和外沿，不再靠一块灰底色。
        // 12-19 起始档按用户“再透一点”“更清透一点”“还是偏糊偏灰”调薄，之后“深色模式的着色也浅一点”再降一档到 28%（岛 36%）：
        // 近黑壁纸上亮度几乎不变，亮内容透出来的更多。
        var ink = GlassStyle.DockSurface(true);
        var island = GlassStyle.IslandSurface(true);
        Assert.InRange(Luma(Composite(ink, 0)), 4, 20);
        Assert.InRange(Luma(Composite(ink, 20)), 16, 25);
        Assert.InRange(Luma(Composite(ink, 255)), 183, 195);
        double gapDark = Luma(Composite(ink, 20)) - Luma(Composite(island, 20));
        Assert.InRange(gapDark, 1, 8);
        Assert.True(Luma(Composite(ink, 255)) - Luma(Composite(ink, 0)) >= 65,
            "Dock 玻璃要透光：亮壁纸/亮窗口能透出来，而不是被压成一块实板");
        // 背后是白窗口时墨水加厚到满档：两边都还是近黑，Dock 不比岛亮太多。
        var inkBright = GlassStyle.DockSurface(true, GlassStyle.TintSteps);
        var islandBright = GlassStyle.IslandSurface(true, GlassStyle.TintSteps);
        Assert.InRange(Luma(Composite(inkBright, 255)), 46, 58);
        Assert.True(Luma(Composite(inkBright, 255)) - Luma(Composite(islandBright, 255)) <= 15,
            "亮背景上也不能和灵动岛拉开太大反差");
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
        // 白字最差情形：岛正好压在一块纯白上（墨水加厚到满档）。HIG Dark Mode 要求前景/背景对比不低于 4.5:1。
        double overWhite = RelativeLuminance(Composite(GlassStyle.IslandSurface(true, GlassStyle.TintSteps), 255));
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
    public void Light_dock_is_clear_glass_not_a_grey_plate()
    {
        // 浅色 Dock（2026-12-19 “浅色模式不要这么灰知道吗 / 学学apple”）：清透近白 #DCE1E9@30%（70% 透出背景）。
        // 暗背景上明显提亮（纯黑上约 67、近黑壁纸上约 84），纯白底上接近白（约 246）不再把亮背景压灰；
        // 白窗口上自适应加厚到 50% 也只有约 240 —— 轮廓靠模糊、折射带、描边和柔和阴影，不靠一层灰。
        var ink = GlassStyle.DockSurface(false);
        Assert.InRange(Luma(Composite(ink, 0)), 62, 72);
        Assert.InRange(Luma(Composite(ink, 255)), 240, 250);
        // 仍要透光：半透明墨水必须真的给背景留出可观比例（alpha ≤ 60%）。
        Assert.True(ink.A <= 0x9A, $"浅色板的透光率不够：alpha=0x{ink.A:X2}");
        double overWhite = Luma(Composite(GlassStyle.DockSurface(false, GlassStyle.TintSteps), 255));
        Assert.InRange(overWhite, 232, 246);
    }

    [Fact]
    public void Light_island_keeps_ink_text_legible_over_a_black_backdrop()
    {
        // 浅色岛仍是文字面：近白胶囊压在最黑的背景上，深色文字对比也要 ≥4.5:1。
        // 主文字色用 MusicIslandWindow.ApplyTheme 里的实际值 #101114（比这里原先用的 #1D1D1F 更深）。
        double overBlack = RelativeLuminance(Composite(GlassStyle.IslandSurface(false), 0));
        double ink = RelativeLuminance(Color.FromRgb(0x10, 0x11, 0x14));
        double contrast = (overBlack + 0.05) / (ink + 0.05);
        Assert.True(contrast >= 4.5, $"浅色岛深字对比度只有 {contrast:F1}:1");
    }

    [Fact]
    public void Glass_rims_follow_the_icon_stroke_algorithm_and_unify_dock_with_island()
    {
        // 2026-12-19 用户：“灵动岛和 Dock 的描边参考我们最新的图标的描边算法，统一一下”→“太粗了 渐变不明显”→“观感是实线
        // 没任何渐变的感觉”。玻璃和图标共用 Core/RimStroke 的环形标尺与画法（左上最亮、左下最暗，角度按外形宽高比归一化），
        // 但取色是玻璃自己的强对比半透明白 key line：深色 7%→44%、浅色 0%→40%（左上亮到左下几乎隐没），
        // 不叠加均匀的倒角亮带（那会把渐变吃掉）；Dock 与灵动岛完全同一套。
        foreach (bool dark in new[] { true, false })
        {
            string theme = dark ? "深色" : "浅色";
            // 两个面完全同一套（不再各配一组）。
            Assert.Equal(GlassStyle.IslandRim(dark), GlassStyle.DockRim(dark));
            var bright = GlassStyle.RimInk(dark, 225);
            var darkest = GlassStyle.RimInk(dark, 122);
            Assert.Equal((255, 255, 255), (bright.R, bright.G, bright.B));
            // 左上（225°）比左下（122°）亮，而且差得够多（不是“实线”）。
            Assert.True(bright.A >= darkest.A + 60, $"{theme} 描边左上到左下要有可见的渐变：{bright.A} vs {darkest.A}");
        }
        Assert.InRange(GlassStyle.RimInk(true, 225).A, 0x6E, 0x70);
        Assert.InRange(GlassStyle.RimInk(true, 122).A, 0x12, 0x13);
        Assert.InRange(GlassStyle.RimInk(false, 225).A, 0x64, 0x66);
        Assert.InRange(GlassStyle.RimInk(false, 122).A, 0x00, 0x02);
        // 浅色板上的最亮描边读起来是高光（比浅色板本身亮）。
        double plate = Luma(Composite(GlassStyle.DockSurface(false), 230));
        var rimOverPlate = Composite(GlassStyle.DockRim(false), (byte)Math.Round(plate));
        Assert.True(Luma(rimOverPlate) >= plate + 10, $"浅色板的描边要高光：{Luma(rimOverPlate):F1} vs {plate:F1}");
    }

    [Fact]
    public void Rim_stroke_ranges_match_the_measured_icon_algorithm()
    {
        // 线宽/倒角比例与图标同一套：128px 画布外沿约 1px、倒角约 1.3px；小板夹到 0.85 / 0.75 DIU。
        Assert.Equal(128 * 0.008, RimStroke.RimWidth(128), 9);
        Assert.Equal(0.85, RimStroke.RimWidth(49), 9);
        Assert.Equal(128 * 0.010, RimStroke.BevelWidth(128), 9);
        Assert.Equal(0.75, RimStroke.BevelWidth(49), 9);
        Assert.True(RimStroke.RimNorm(225) > 0.99, "左上应当是最亮点");
        Assert.True(RimStroke.RimNorm(122) < 0.05, "左下应当是最暗点");
        Assert.InRange(RimStroke.WhiteShade(225, false).R, 235, 237);
        Assert.InRange(RimStroke.WhiteShade(122, false).R, 207, 209);
        Assert.InRange(RimStroke.WhiteShade(225, true).R, 248, 250);
        Assert.InRange(RimStroke.KeyLineInk(225, true).A, 0x4C, 0x4D);
        Assert.InRange(RimStroke.KeyLineInk(122, true).A, 0x22, 0x23);
        Assert.InRange(RimStroke.KeyLineInk(225, false).A, 0x32, 0x33);
        Assert.InRange(RimStroke.KeyLineInk(122, false).A, 0x08, 0x09);
    }

    [Fact]
    public void Rim_angle_is_normalised_to_the_outline_aspect_like_an_icon()
    {
        // 图标是正方形：屏幕角度就是标尺角度；长条玻璃板按宽高归一化后，四个角落在和图标相同的
        // 225°/315°/135°/45°（左上最亮、左下最暗），渐变才能沿长边铺开 —— 否则长边只占标尺 ~40°，看着是纯色。
        Assert.Equal(225, RimStroke.PerimeterAngle(0, 0, 5, 5, 5, 5), 6);
        Assert.Equal(315, RimStroke.PerimeterAngle(10, 0, 5, 5, 5, 5), 6);
        Assert.Equal(135, RimStroke.PerimeterAngle(0, 10, 5, 5, 5, 5), 6);
        Assert.Equal(45, RimStroke.PerimeterAngle(10, 10, 5, 5, 5, 5), 6);
        Assert.Equal(225, RimStroke.PerimeterAngle(0, 500, 500, 520, 500, 20), 6);
        Assert.Equal(315, RimStroke.PerimeterAngle(1000, 500, 500, 520, 500, 20), 6);
        Assert.Equal(135, RimStroke.PerimeterAngle(0, 540, 500, 520, 500, 20), 6);
        Assert.Equal(45, RimStroke.PerimeterAngle(1000, 540, 500, 520, 500, 20), 6);
    }

    [Fact]
    public void Tint_level_follows_the_backdrop_luma_monotonically()
    {
        // 档位 0 = 近黑壁纸（背后 ≤ 36），满档 = 纯白窗口（背后 ≥ 219）；中间单调不回退。
        Assert.Equal(0, GlassStyle.TintLevel(GlassStyle.BackdropLuma(24, 24, 28)));
        Assert.Equal(0, GlassStyle.TintLevel(0.0));
        Assert.Equal(GlassStyle.TintSteps, GlassStyle.TintLevel(GlassStyle.BackdropLuma(255, 255, 255)));
        Assert.Equal(GlassStyle.TintSteps, GlassStyle.TintLevel(1.0));
        Assert.Equal(1.0, GlassStyle.BackdropLuma(255, 255, 255), 9);
        int last = -1;
        for (double luma = 0; luma <= 1.0; luma += 0.01)
        {
            int level = GlassStyle.TintLevel(luma);
            Assert.InRange(level, last, GlassStyle.TintSteps);
            last = level;
        }
    }

    [Fact]
    public void Bright_backdrop_thickens_both_inks_without_flipping_the_theme()
    {
        // Apple Liquid Glass（Regular）：色相不翻转，只调 tint 量。深色墨水越亮越厚保住近黑，
        // 浅色墨水越亮越厚是为了和白窗口拉得开。
        foreach (bool island in new[] { false, true })
        {
            Assert.True(GlassStyle.BodyAlpha(true, island, GlassStyle.TintSteps) > GlassStyle.BodyAlpha(true, island, 0));
            Assert.True(GlassStyle.BodyAlpha(false, island, GlassStyle.TintSteps) > GlassStyle.BodyAlpha(false, island, 0));
        }
        // 墨水的色相在每个档位上都不变（只有 alpha 变）。
        var dark0 = GlassStyle.DockSurface(true, 0);
        var darkMax = GlassStyle.DockSurface(true, GlassStyle.TintSteps);
        Assert.Equal((dark0.R, dark0.G, dark0.B), (darkMax.R, darkMax.G, darkMax.B));
        // 浅色文字面压在白窗口上（满档）深字仍要读得清。
        double overWhite = RelativeLuminance(Composite(GlassStyle.IslandSurface(false, GlassStyle.TintSteps), 255));
        double ink = RelativeLuminance(Color.FromRgb(0x1D, 0x1D, 0x1F));
        Assert.True((overWhite + 0.05) / (ink + 0.05) >= 4.5);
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
    public void Glass_drop_shadow_is_a_smooth_falloff_with_no_banding()
    {
        // 2026-12-19 用户：浅色玻璃 + 亮壁纸下，旧的三层硬边阴影带露成同心弧线。现在改成 16 步同心细描边，
        // alpha 从板沿向外单调递减到 0，相邻步只差几级（看不出台阶），深色比浅色重，整体偏向下。
        foreach (bool dark in new[] { true, false })
        {
            int prev = GlassStyle.ShadowAlpha(dark, 0);
            for (int k = 1; k < GlassStyle.ShadowSteps; k++)
            {
                int a = GlassStyle.ShadowAlpha(dark, k);
                Assert.True(a <= prev, "阴影 alpha 应当向外单调递减");
                Assert.True(prev - a <= (dark ? 12 : 4), $"{k}: 相邻步 alpha 跳变过大 {prev}->{a}");
                prev = a;
            }
            Assert.Equal(0, prev);
        }
        Assert.InRange(GlassStyle.ShadowAlpha(true, 0), 80, 95);
        Assert.InRange(GlassStyle.ShadowAlpha(false, 0), 10, 17);
        Assert.True(GlassStyle.ShadowExtent >= 8 && GlassStyle.ShadowDrop > 0);
    }

    [Fact]
    public void Glass_faces_stack_depth_layers_in_both_themes()
    {
        foreach (bool dark in new[] { true, false })
        {
            var dock = GlassStyle.DockFace(dark);
            string theme = dark ? "深色" : "浅色";
            // 平涂没有玻璃质感：体渐变（上亮下暗）+ 顶部高光 + 底部内阴影；描边由 RimStroke 统一画（见上一条测试）。
            Assert.True(Luma(dock.Top) > Luma(dock.Bottom), $"{theme} Dock 玻璃体应当上亮下暗");
            Assert.True(dock.Sheen.A > 0x10, $"{theme} Dock 顶部要有高光");
            Assert.True(dock.Shade.A > 0, $"{theme} Dock 底部要有内阴影");
            Assert.True(dock.Sheen.A > dock.Shade.A, $"{theme} 顶部主光要强于底部内阴影");

            var island = GlassStyle.IslandFace(dark);
            Assert.True(Luma(island.Top) > Luma(island.Bottom), $"{theme} 灵动岛玻璃体应当上亮下暗");
            Assert.True(island.Sheen.A > 0 && island.Shade.A > 0, $"{theme} 灵动岛也要有高光和内阴影");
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

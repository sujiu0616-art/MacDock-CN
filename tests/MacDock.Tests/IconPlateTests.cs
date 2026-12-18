using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacDock.Core;

namespace MacDock.Tests;

/// <summary>图标底板的颜色与材质：白底是 Apple 式的纵向渐变；描边按主题分两套——浅色压暗影线、深色提亮光线。</summary>
public class IconPlateTests
{
    const int Size = 128;

    /// <summary>全透明的 4×4 图标：画出来只剩底板，可以逐像素量材质。</summary>
    static BitmapSource Transparent()
    {
        var transparent = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Pbgra32, null, new byte[4 * 4 * 4], 4 * 4);
        transparent.Freeze();
        return transparent;
    }

    static (byte[] Pixels, int Stride) Render(string style, BitmapSource? icon = null, bool dark = false, int side = Size)
    {
        var plate = Assert.IsAssignableFrom<BitmapSource>(IconArt.Squircle(icon ?? Transparent(), side, "material-probe", style, dark));
        Assert.Equal(PixelFormats.Pbgra32, plate.Format);
        var stride = side * 4;
        var pixels = new byte[stride * side];
        plate.CopyPixels(pixels, stride, 0);
        return (pixels, stride);
    }

    /// <summary>取一个像素，返回非预乘的 RGBA。</summary>
    static (byte R, byte G, byte B, byte A) At(byte[] pixels, int stride, int x, int y)
    {
        int i = y * stride + x * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]);
    }

    static double Luma((byte R, byte G, byte B, byte A) c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;

    [Fact]
    public void White_plate_follows_the_apple_vertical_gradient()
    {
        var (pixels, stride) = Render("white");
        // 避开最外沿的描边/高光带，只量内部底色。
        var top = At(pixels, stride, Size / 2, 10);
        var bottom = At(pixels, stride, Size / 2, Size - 10);

        Assert.Equal(255, top.A);
        Assert.Equal(255, bottom.A);
        Assert.InRange(top.R, 253, 255);
        Assert.InRange(bottom.R, 236, 238);
        Assert.Equal(top.R, top.G);
        Assert.Equal(top.G, top.B);
        Assert.Equal(bottom.R, bottom.G);
        Assert.Equal(bottom.G, bottom.B);
        Assert.True(top.R > bottom.R + 12, "白板应当自上而下变柔和，而不是平涂纯白");
    }

    [Fact]
    public void Light_mode_white_plate_has_a_fine_rim_and_a_lit_inner_edge()
    {
        var (pixels, stride) = Render("white", dark: false);
        const int mid = Size / 2;
        var top = At(pixels, stride, mid, 10);
        var topRim = At(pixels, stride, mid, 0);
        var bottom = At(pixels, stride, mid, Size - 10);
        var innerEdge = At(pixels, stride, mid, Size - 2);
        var bottomRim = At(pixels, stride, mid, Size - 1);

        // 浅色模式：外沿是中性灰细线（暗影线），顶部/底部都比紧挨着的内部暗，而不是一整圈硬黑边。
        foreach (var p in new[] { topRim, bottomRim })
        {
            Assert.Equal(255, p.A);
            Assert.True(Math.Abs(p.R - p.G) <= 1 && Math.Abs(p.G - p.B) <= 1, "描边应当是中性灰");
        }
        Assert.True(topRim.R < top.R - 15, "顶部描边要能在白底上勾出极细的边界");
        Assert.True(bottomRim.R < bottom.R - 15, "底部描边要压住浅灰渐变，不能融进透明 Dock");
        Assert.True(bottomRim.R <= topRim.R, "描边向下略加深，和底色的明暗方向一致");

        // 内沿高光：底部在描边内侧先回亮（Apple Music 白色图标底部 #ECECEC → #F5F5F5 的倒角），再落到外沿描边。
        Assert.True(innerEdge.R > bottom.R + 5, "描边内侧要有半透明白提亮，形成玻璃倒角");
        Assert.True(innerEdge.R > bottomRim.R + 25, "高光带与最外沿描边要分得开，不能糊成同一条灰边");
    }

    [Fact]
    public void White_plate_rim_gradient_runs_around_the_perimeter()
    {
        // 256px 下描边约 2px，避开 128px 发丝线的抗锯齿噪声，验证沿周长的环形明暗：
        // 顶部从左到右渐暗、底部从左到右渐亮、左边从上到下渐暗、右边从上到下略亮。
        const int side = 256;
        var (pixels, stride) = Render("white", dark: false, side: side);
        var topLeft = At(pixels, stride, 60, 1);
        var topRight = At(pixels, stride, 192, 1);
        var bottomLeft = At(pixels, stride, 60, side - 2);
        var bottomRight = At(pixels, stride, 192, side - 2);
        var leftTop = At(pixels, stride, 1, 60);
        var leftBottom = At(pixels, stride, 1, 184);
        var rightTop = At(pixels, stride, side - 2, 80);
        var rightBottom = At(pixels, stride, side - 2, 200);
        Assert.True(topLeft.R >= topRight.R + 5, $"顶部描边应向右渐暗：{topLeft.R} → {topRight.R}");
        Assert.True(bottomRight.R >= bottomLeft.R + 8, $"底部描边应向右渐亮：{bottomLeft.R} → {bottomRight.R}");
        Assert.True(leftTop.R >= leftBottom.R + 10, $"左边描边应向下渐暗：{leftTop.R} → {leftBottom.R}");
        Assert.True(rightBottom.R >= rightTop.R + 1, $"右边描边应向下略亮：{rightTop.R} → {rightBottom.R}");
        Assert.True(topLeft.R >= bottomLeft.R + 15, "最亮在左上、最暗在左下，描边不是简单的上浅下深");
    }

    [Fact]
    public void Dark_mode_white_plate_rim_is_brighter_than_the_light_mode_one()
    {
        const int side = 256;
        var (light, lStride) = Render("white", dark: false, side: side);
        var (dark, dStride) = Render("white", dark: true, side: side);
        const int mid = side / 2;
        var lightRim = At(light, lStride, mid, 1);
        var darkRim = At(dark, dStride, mid, 1);
        var darkTop = At(dark, dStride, mid, 20);

        // 深色模式 = 高光线：白板描边比浅色模式那圈明显更亮（224–250 vs 208–237），但仍是白板的最外沿。
        Assert.True(darkRim.R >= lightRim.R + 8, $"深色白板描边应比浅色亮：{darkRim.R} vs {lightRim.R}");
        Assert.True(darkRim.R <= 255 && darkRim.R >= 215);
        Assert.True(darkRim.R < darkTop.R + 2);
        // 同一套沿周长的明暗方向（顶部向右渐暗、最亮在左上）不能变。
        var topLeft = At(dark, dStride, 60, 1);
        var topRight = At(dark, dStride, 192, 1);
        var bottomLeft = At(dark, dStride, 60, side - 2);
        Assert.True(topLeft.R >= topRight.R + 5, $"深色描边也应顶部向右渐暗：{topLeft.R} → {topRight.R}");
        Assert.True(topLeft.R >= bottomLeft.R + 12, $"深色描边最亮在左上、最暗在左下：{topLeft.R} → {bottomLeft.R}");
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("black")]
    [InlineData("#1A1A1D")]
    public void Dark_mode_dark_plates_carry_a_light_rim(string style)
    {
        var (pixels, stride) = Render(style, dark: true);
        const int mid = Size / 2;
        var plate = At(pixels, stride, mid, mid);
        var topRim = At(pixels, stride, mid, 0);
        var bottomRim = At(pixels, stride, mid, Size - 1);
        var justInside = At(pixels, stride, mid, Size - 6);

        Assert.Equal(255, plate.A);
        Assert.True(plate.R < 60 && plate.B < 70, $"深色底板应当够深：{plate.R},{plate.G},{plate.B}");
        // 深色模式 = 半透明白高光：比底板亮，深色图标落到暗 Dock 板上仍有轮廓。
        foreach (var p in new[] { topRim, bottomRim })
        {
            Assert.Equal(255, p.A);
            Assert.True(Math.Abs(p.R - p.B) <= 8, "白高光叠在冷底板上只带一点底色，整体仍是中性光");
            Assert.True(p.R > plate.R + 12, $"深色模式的描边要比底板亮：{p.R} vs {plate.R}");
        }
        // 和白板描边同一套明暗：左上最亮、左下最暗、顶部向右渐暗。
        var topLeft = At(pixels, stride, 30, 0);
        var topRight = At(pixels, stride, 96, 0);
        var bottomLeft = At(pixels, stride, 30, Size - 1);
        Assert.True(topLeft.R >= topRight.R + 5, $"顶部描边应向右渐暗：{topLeft.R} → {topRight.R}");
        Assert.True(topLeft.R >= bottomLeft.R + 12, $"最亮在左上、最暗在左下：{topLeft.R} → {bottomLeft.R}");
        // 深色板不臆造白板那种内沿高光：描边内侧直接就是底板色。
        Assert.True(justInside.R <= plate.R + 3, "深色板只描一圈细线，内侧不该多出一条高光带");
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("black")]
    [InlineData("#1A1A1D")]
    public void Light_mode_dark_plates_carry_a_subtler_light_highlight_than_dark_mode(string style)
    {
        const int side = 256;
        var (lightPixels, lightStride) = Render(style, dark: false, side: side);
        var (darkPixels, darkStride) = Render(style, dark: true, side: side);
        const int mid = side / 2;
        var plate = At(lightPixels, lightStride, mid, mid);
        var lightRim = At(lightPixels, lightStride, mid, 1);
        var lightTopLeft = At(lightPixels, lightStride, 60, 1);
        var darkRim = At(darkPixels, darkStride, mid, 1);

        // Apple Liquid Glass 的路子：深色/彩色板在两种主题下都是白色玻璃高光（不是浅色模式描黑边），
        // 深色模式更亮、浅色模式更弱；同一套左上最亮、左下最暗的标尺。
        Assert.Equal(255, lightRim.A);
        Assert.True(lightRim.R > plate.R + 10, $"浅色模式也应是亮的高光：{lightRim.R} vs {plate.R}");
        Assert.True(lightTopLeft.R >= lightRim.R - 2, "高光左上最亮");
        Assert.True(Math.Abs(lightRim.R - lightRim.B) <= 4, "白高光叠在冷底板上整体仍是中性光");
        double lightLift = lightRim.R - plate.R;
        double darkLift = darkRim.R - plate.R;
        Assert.True(darkLift >= lightLift + 10, $"深色模式的玻璃高光应明显强于浅色：{darkLift} vs {lightLift}");
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("black")]
    public void Dark_plates_follow_a_system_dark_gradient(string style)
    {
        var (pixels, stride) = Render(style, dark: true);
        const int mid = Size / 2;
        var top = At(pixels, stride, mid, Size / 4);
        var bottom = At(pixels, stride, mid, Size * 3 / 4);

        // Apple System Dark 思路：深色底板不是一块平涂，顶部稍亮、底部稍暗，给白色图形垫底。
        Assert.Equal(255, top.A);
        Assert.Equal(255, bottom.A);
        Assert.True(Luma(top) > Luma(bottom) + 10, $"深色底板应当上亮下暗：{Luma(top):F1} → {Luma(bottom):F1}");
        Assert.True(top.R < 90 && bottom.R < 60, "深色底板仍是深色，不能亮成灰板");
        Assert.True(top.B > top.R && bottom.B > bottom.R, "深色底板是冷调近黑");
    }

    [Fact]
    public void Filled_icons_carry_a_glass_highlight_in_both_themes_with_a_stronger_dark_one()
    {
        var blue = new byte[4 * 4 * 4];
        for (int i = 0; i < blue.Length; i += 4) { blue[i] = 0xF0; blue[i + 1] = 0x40; blue[i + 2] = 0x20; blue[i + 3] = 0xFF; }
        var icon = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Pbgra32, null, blue, 4 * 4);
        icon.Freeze();

        const int mid = Size / 2;
        var (darkPixels, darkStride) = Render("fill", icon, dark: true);
        var (lightPixels, lightStride) = Render("fill", icon, dark: false);
        var darkBody = At(darkPixels, darkStride, mid, 10);
        var darkRim = At(darkPixels, darkStride, mid, 0);
        var lightBody = At(lightPixels, lightStride, mid, 10);
        var lightRim = At(lightPixels, lightStride, mid, 0);

        Assert.True(darkBody.B > 200 && darkBody.R < 64, "板子应当是图标自己的蓝");
        Assert.Equal(255, darkRim.A);
        Assert.Equal(255, lightRim.A);
        // 两种主题都是白色玻璃高光（不再给浅色 fill 图标描黑边），深色模式提亮更多。
        double lightLift = Luma(lightRim) - Luma(lightBody);
        double darkLift = Luma(darkRim) - Luma(darkBody);
        Assert.True(lightLift >= 8, $"浅色模式也要有玻璃高光：{lightLift:F0}");
        Assert.True(darkLift >= lightLift + 8, $"深色模式高光应更强：{darkLift:F0} vs {lightLift:F0}");
    }

    [Fact]
    public void Raw_icons_keep_their_transparent_background_without_a_rim()
    {
        var (pixels, stride) = Render("raw");
        const int mid = Size / 2;
        Assert.Equal(0, At(pixels, stride, mid, mid).A);
        Assert.Equal(0, At(pixels, stride, mid, 1).A);
    }
}

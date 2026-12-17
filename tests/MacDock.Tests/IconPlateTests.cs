using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacDock.Core;

namespace MacDock.Tests;

/// <summary>图标底板的颜色与材质：白底不是一块平涂的纯白，而是 Apple 白色系图标的纵向渐变。</summary>
public class IconPlateTests
{
    const int Size = 128;

    /// <summary>全透明的 4×4 图标：画出来只剩白色玻璃底板，可以逐像素量材质。</summary>
    static (byte[] Pixels, int Stride) RenderWhitePlate()
    {
        var transparent = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Pbgra32, null, new byte[4 * 4 * 4], 4 * 4);
        transparent.Freeze();
        var plate = Assert.IsAssignableFrom<BitmapSource>(IconArt.Squircle(transparent, Size, "material-probe", "white"));
        Assert.Equal(PixelFormats.Pbgra32, plate.Format);
        var stride = Size * 4;
        var pixels = new byte[stride * Size];
        plate.CopyPixels(pixels, stride, 0);
        return (pixels, stride);
    }

    /// <summary>取一个像素，返回非预乘的 RGBA。</summary>
    static (byte R, byte G, byte B, byte A) At(byte[] pixels, int stride, int x, int y)
    {
        int i = y * stride + x * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]);
    }

    [Fact]
    public void White_plate_follows_the_apple_vertical_gradient()
    {
        var (pixels, stride) = RenderWhitePlate();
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
    public void White_plate_has_a_fine_rim_and_a_lit_inner_edge()
    {
        var (pixels, stride) = RenderWhitePlate();
        const int mid = Size / 2;
        var top = At(pixels, stride, mid, 10);
        var topRim = At(pixels, stride, mid, 1);
        var bottom = At(pixels, stride, mid, Size - 10);
        var innerEdge = At(pixels, stride, mid, Size - 5);
        var bottomRim = At(pixels, stride, mid, Size - 2);

        // 外沿：中性灰细线，顶部/底部都比紧挨着的内部暗，而不是一整圈硬黑边。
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

        // 描边本身沿周长渐变，直边也是一路过渡，不是四条平色线：
        // 顶部从左到右渐暗、底部从左到右渐亮、左边从上到下渐暗、右边从上到下略亮。
        var topLeft = At(pixels, stride, 30, 1);
        var topRight = At(pixels, stride, 96, 1);
        var bottomLeft = At(pixels, stride, 30, Size - 2);
        var bottomRight = At(pixels, stride, 96, Size - 2);
        var leftTop = At(pixels, stride, 1, 30);
        var leftBottom = At(pixels, stride, 1, 92);
        var rightTop = At(pixels, stride, Size - 2, 40);
        var rightBottom = At(pixels, stride, Size - 2, 100);
        Assert.True(topLeft.R >= topRight.R + 5, $"顶部描边应向右渐暗：{topLeft.R} → {topRight.R}");
        Assert.True(bottomRight.R >= bottomLeft.R + 8, $"底部描边应向右渐亮：{bottomLeft.R} → {bottomRight.R}");
        Assert.True(leftTop.R >= leftBottom.R + 10, $"左边描边应向下渐暗：{leftTop.R} → {leftBottom.R}");
        Assert.True(rightBottom.R >= rightTop.R + 2, $"右边描边应向下略亮：{rightTop.R} → {rightBottom.R}");
        Assert.True(topLeft.R >= bottomLeft.R + 15, "最亮在左上、最暗在左下，描边不是简单的上浅下深");
    }
}

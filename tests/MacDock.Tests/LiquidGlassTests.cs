using MacDock.Core;
using MacDock.Interop;

namespace MacDock.Tests;

/// <summary>
/// 液态玻璃那张静止副本的纯像素计算（2026-12-19 起的混合玻璃）：轻模糊、边缘折射带，以及"玻璃背后动没动"的比较。
/// 副本画在系统模糊上面、墨水层底下，所以这里只管像素，不涉及任何着色。
/// </summary>
public class LiquidGlassTests
{
    static byte[] Solid(int w, int h, byte b, byte g, byte r)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
        return px;
    }

    static void Set(byte[] px, int w, int x, int y, byte b, byte g, byte r)
    {
        int i = (y * w + x) * 4;
        px[i] = b; px[i + 1] = g; px[i + 2] = r;
    }

    [Fact]
    public void Blur_leaves_a_flat_image_alone_and_keeps_alpha_opaque()
    {
        var src = Solid(16, 8, 10, 200, 30);
        src[3] = 0;   // 截屏的 alpha 字节没有意义，模糊之后必须一律是 255
        var dst = new byte[src.Length];
        var scratch = new byte[src.Length];
        LiquidGlass.Blur(src, dst, scratch, 16, 8, LiquidGlass.BlurRadiusPx);
        for (int i = 0; i < src.Length; i += 4)
        {
            Assert.Equal(10, dst[i]);
            Assert.Equal(200, dst[i + 1]);
            Assert.Equal(30, dst[i + 2]);
            Assert.Equal(255, dst[i + 3]);
        }
    }

    [Fact]
    public void Blur_softens_a_step_edge_but_keeps_the_far_fields()
    {
        // 左半 0、右半 200 的竖直台阶：紧挨台阶的像素落在两者之间，远离台阶的地方原样。
        const int w = 64, h = 8;
        var src = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) { byte v = (byte)(x < w / 2 ? 0 : 200); Set(src, w, x, y, v, v, v); }
        var dst = new byte[src.Length];
        var scratch = new byte[src.Length];
        LiquidGlass.Blur(src, dst, scratch, w, h, 4);
        int mid = w / 2;
        Assert.InRange(dst[(mid - 1) * 4], 1, 99);
        Assert.InRange(dst[mid * 4], 101, 199);
        Assert.Equal(0, dst[4 * 4]);
        Assert.Equal(200, dst[(w - 5) * 4]);
    }

    [Fact]
    public void Lens_shift_pulls_towards_the_centre_and_stops_at_the_bezel()
    {
        Assert.Equal(LiquidGlass.LensPx, LiquidGlass.LensShift(0), 9);
        double last = double.MaxValue;
        for (double inside = 0; inside <= LiquidGlass.BezelPx; inside += 0.5)
        {
            double shift = LiquidGlass.LensShift(inside);
            Assert.True(shift <= last + 1e-9, $"{inside}: {shift} 应当不大于 {last}");
            last = shift;
        }
        Assert.Equal(0, LiquidGlass.LensShift(LiquidGlass.BezelPx));
        Assert.Equal(0, LiquidGlass.LensShift(LiquidGlass.BezelPx + 40));
        Assert.Equal(0, LiquidGlass.LensShift(-0.5));
    }

    [Fact]
    public void Render_copies_the_blurred_backdrop_inside_an_opaque_outline()
    {
        // 区域 100×60，板在 (20,10) 60×40、直角。板心（离四边都超过折射带）就是轻模糊副本原样，alpha 255；
        // 边缘副本故意是另一个颜色，板心不该沾到它。
        const int w = 100, h = 60, pl = 20, pt = 10, pw = 60, ph = 40;
        var soft = Solid(w, h, 11, 220, 33);
        var rim = Solid(w, h, 255, 0, 0);
        var o = new byte[pw * ph * 4];
        LiquidGlass.Render(soft, rim, w, h, pl, pt, pw, ph, 0, o);
        Assert.Equal(pw * ph * 4, o.Length);
        int bezel = (int)LiquidGlass.BezelPx;
        for (int y = 0; y < ph; y++)
        {
            for (int x = 0; x < pw; x++)
            {
                int i = (y * pw + x) * 4;
                Assert.Equal(255, o[i + 3]);
                if (x < bezel || x >= pw - bezel || y < bezel || y >= ph - bezel) continue;
                Assert.Equal(11, o[i]);
                Assert.Equal(220, o[i + 1]);
                Assert.Equal(33, o[i + 2]);
            }
        }
    }

    [Fact]
    public void Render_lenses_every_edge_inwards()
    {
        // 边缘副本：板最外沿两列/两行是黑的，往里全白。折射是凸透镜放大 —— 往板中心取样，
        // 所以四条边最外沿的像素都该读到里面的白，而不是自己脚下那圈黑（12-19 的 spike 里左边和上下边取反了）。
        const int w = 100, h = 60, pl = 20, pt = 10, pw = 60, ph = 40;
        var soft = Solid(w, h, 255, 255, 255);
        var rim = Solid(w, h, 255, 255, 255);
        for (int y = pt; y < pt + ph; y++)
        {
            Set(rim, w, pl, y, 0, 0, 0); Set(rim, w, pl + 1, y, 0, 0, 0);
            Set(rim, w, pl + pw - 1, y, 0, 0, 0); Set(rim, w, pl + pw - 2, y, 0, 0, 0);
        }
        for (int x = pl; x < pl + pw; x++)
        {
            Set(rim, w, x, pt, 0, 0, 0); Set(rim, w, x, pt + 1, 0, 0, 0);
            Set(rim, w, x, pt + ph - 1, 0, 0, 0); Set(rim, w, x, pt + ph - 2, 0, 0, 0);
        }
        var o = new byte[pw * ph * 4];
        LiquidGlass.Render(soft, rim, w, h, pl, pt, pw, ph, 0, o);
        int Px(int x, int y) => o[(y * pw + x) * 4];
        Assert.True(Px(0, ph / 2) > 200, $"左沿取到了外面的黑（{Px(0, ph / 2)}）");
        Assert.True(Px(pw - 1, ph / 2) > 200, $"右沿取到了外面的黑（{Px(pw - 1, ph / 2)}）");
        Assert.True(Px(pw / 2, 0) > 200, $"上沿取到了外面的黑（{Px(pw / 2, 0)}）");
        Assert.True(Px(pw / 2, ph - 1) > 200, $"下沿取到了外面的黑（{Px(pw / 2, ph - 1)}）");
    }

    [Fact]
    public void Render_blends_the_rim_copy_into_the_soft_copy_across_the_bezel()
    {
        // 板心是软副本（灰 128）；离下沿 9.5px（还在带里，贴着内沿）的像素只有 5% 取边缘副本，离边 10.5px 就全是软副本，没有接缝。
        const int w = 100, h = 60, pl = 20, pt = 10, pw = 60, ph = 40;
        var soft = Solid(w, h, 128, 128, 128);
        var rim = Solid(w, h, 255, 255, 255);
        var o = new byte[pw * ph * 4];
        LiquidGlass.Render(soft, rim, w, h, pl, pt, pw, ph, 0, o);
        Assert.InRange(o[(4 * pw + 30) * 4], 197, 199);
        Assert.Equal(134, o[(30 * pw + 30) * 4]);
        Assert.Equal(128, o[(29 * pw + 30) * 4]);
    }

    [Fact]
    public void Change_score_ignores_the_plate_and_masked_glass_but_sees_the_ring()
    {
        // 区域 40×20；本板 (10,5)-(30,15)；另一块玻璃面 (30,0)-(36,20)。
        const int w = 40, h = 20;
        var plate = new RECT(10, 5, 30, 15);
        var masks = new[] { new RECT(30, 0, 36, 20) };
        var a = Solid(w, h, 60, 60, 60);
        var b = (byte[])a.Clone();
        // 本板之内、以及被挖掉的另一块玻璃面上怎么变都不算：那是我们自己的像素。
        for (int y = 5; y < 15; y++)
            for (int x = 10; x < 30; x++) Set(b, w, x, y, 255, 255, 255);
        for (int y = 0; y < h; y++)
            for (int x = 30; x < 36; x++) Set(b, w, x, y, 255, 255, 255);
        Assert.Equal(0, LiquidGlass.ChangeScore(a, b, w, h, plate, masks));
        // 露出背后内容的那一圈变了才算：左侧 6 列变白。
        for (int y = 0; y < h; y++)
            for (int x = 0; x < 6; x++) Set(b, w, x, y, 255, 255, 255);
        double score = LiquidGlass.ChangeScore(a, b, w, h, plate, masks);
        Assert.True(score > 10, $"score={score}");
        Assert.True(LiquidGlass.IsMoving(score));
    }

    [Fact]
    public void Sub_threshold_noise_is_not_movement()
    {
        const int w = 40, h = 20;
        var a = Solid(w, h, 60, 60, 60);
        var b = Solid(w, h, 61, 61, 61);
        double score = LiquidGlass.ChangeScore(a, b, w, h, new RECT(10, 5, 30, 15), []);
        Assert.Equal(1, score, 6);
        Assert.False(LiquidGlass.IsMoving(score));
    }

    [Fact]
    public void A_thin_moving_bar_in_the_ring_counts_as_movement()
    {
        // 变化量取"最动静的那一小块"，不看整圈平均：一根 3px 宽的动条经过板左边的 16px 方块就该判成在动
        // （整圈平均的话它连 1 都不到 —— 2026-12-19 harness 里一根 16px 的动条就这样漏掉了）。
        const int w = 200, h = 100;
        var plate = new RECT(40, 20, 160, 80);
        var a = Solid(w, h, 0, 0, 0);
        var b = (byte[])a.Clone();
        for (int y = 0; y < h; y++)
            for (int x = 2; x < 5; x++) Set(b, w, x, y, 255, 255, 255);
        double score = LiquidGlass.ChangeScore(a, b, w, h, plate, []);
        Assert.True(score > 40, $"score={score}");
        Assert.True(LiquidGlass.IsMoving(score));
        // 几个像素的噪点（托盘小点、1–2px 的图标变化）不算。
        var c = (byte[])a.Clone();
        for (int y = 90; y < 92; y++)
            for (int x = 2; x < 4; x++) Set(c, w, x, y, 255, 255, 255);
        Assert.False(LiquidGlass.IsMoving(LiquidGlass.ChangeScore(a, c, w, h, plate, [])));
    }

    [Fact]
    public void Region_score_looks_only_inside_the_given_area()
    {
        const int w = 80, h = 40;
        var area = new RECT(20, 10, 60, 30);
        var a = Solid(w, h, 10, 10, 10);
        var b = (byte[])a.Clone();
        for (int y = 0; y < 10; y++)
            for (int x = 0; x < 20; x++) Set(b, w, x, y, 240, 240, 240);   // 区域外
        Assert.Equal(0, LiquidGlass.RegionScore(a, b, w, h, area));
        for (int y = 12; y < 20; y++)
            for (int x = 24; x < 30; x++) Set(b, w, x, y, 240, 240, 240);   // 区域内一小块
        Assert.True(LiquidGlass.IsMoving(LiquidGlass.RegionScore(a, b, w, h, area)));
    }

    [Fact]
    public void Mean_reads_the_plate_area_of_the_capture()
    {
        var px = Solid(40, 20, 10, 200, 30);
        var mean = LiquidGlass.Mean(px, 40, 20, new RECT(10, 5, 30, 15));
        Assert.Equal(30, mean.R);
        Assert.Equal(200, mean.G);
        Assert.Equal(10, mean.B);
        // 板的一部分在屏幕外（负坐标 / 超出图像）也不会越界。
        var part = LiquidGlass.Mean(px, 40, 20, new RECT(-8, -3, 30, 15));
        Assert.Equal(30, part.R);
        var far = LiquidGlass.Mean(px, 40, 20, new RECT(100, 100, 120, 130));
        Assert.Equal((0, 0, 0), far);
    }

    [Fact]
    public void Render_leaves_rows_outside_the_capture_transparent()
    {
        // 板比截取区域大：露在区域外的那部分（例如收起时滑出屏幕顶）alpha 必须是 0，区域内的部分照常画。
        const int w = 60, h = 30, pl = 10, pt = -5, pw = 60, ph = 40;
        var soft = Solid(w, h, 10, 200, 30);
        var rim = Solid(w, h, 10, 200, 30);
        var o = new byte[pw * ph * 4];
        LiquidGlass.Render(soft, rim, w, h, pl, pt, pw, ph, 0, o);
        // 板的 x 0..49 列、y 5..34 行落在区域内；x 50..59 列落在区域右边之外，y 0..4 行在区域上边之外，y 35..39 行在区域下边之外。
        Assert.Equal(255, o[(20 * pw + 30) * 4 + 3]);
        Assert.Equal(200, o[(20 * pw + 30) * 4 + 1]);
        Assert.Equal(0, o[(2 * pw + 30) * 4 + 3]);
        Assert.Equal(0, o[(37 * pw + 30) * 4 + 3]);
        Assert.Equal(0, o[(20 * pw + 55) * 4 + 3]);
    }
}

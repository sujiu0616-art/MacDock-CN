using System.Buffers;
using MacDock.Interop;

namespace MacDock.Core;

/// <summary>
/// The "liquid" half of the hybrid glass (2026-12-19): the pixel maths for the still copy of the backdrop that the ink
/// layer draws over the system's live blur once nothing moves behind it (the state machine is <c>UI/GlassMaterial</c>).
///
/// 系统合成器的实时模糊是固定的一团重磨砂（边缘过渡约 75px ≈ σ29px，调不小、做不了折射），所以玻璃分两种状态：
/// 背后内容在动 → 只留系统模糊（零延迟）；背后静止 → 把背后那一块截下来，轻模糊 + 边缘透镜折射，盖在系统模糊上淡入。
/// 两种状态的着色、描边、阴影完全一样（都由 <see cref="GlassStyle"/> 画在更上面），只有清晰度不同。
/// 这里全部是物理像素上的纯函数，不碰窗口，直接单测。
/// </summary>
internal static class LiquidGlass
{
    /// <summary>静止副本的模糊：盒式滤波半宽（三遍盒式 ≈ σ2.5px 的高斯；12-19 用户“更清透”“还是偏糊”6 → 4 → 2）。底下那层系统模糊约 σ29px。</summary>
    public const int BlurRadiusPx = 2;
    /// <summary>边缘透镜带的取样源更清晰：折射要看得见，带里的内容不能先被糊掉。</summary>
    public const int RimBlurRadiusPx = 1;
    /// <summary>透镜带宽度：离板沿这么近的像素往板中心取样（凸透镜放大）。</summary>
    public const double BezelPx = 10;
    /// <summary>最外沿的像素把颜色从多远（往中心）取来。</summary>
    public const double LensPx = 7;
    public const double LensDecay = 2.0;
    /// <summary>离板沿这么近的像素不参与"背后动没动"的比较：板自己的抗锯齿边和阴影在那里。</summary>
    public const int OutlineAllowancePx = 3;
    /// <summary>变化量按这么大的方块分开算、取最大的那一块：细小的动的东西（一根动条、一个光标）不会被整圈平均掉。</summary>
    public const int BlockPx = 16;
    /// <summary>一个小块里平均每通道差（0–255）超过它算"背后动了"：几像素的噪点（托盘小点、1–2px 的图标变化）不算。</summary>
    public const double MovingScore = 6.0;

    /// <summary>
    /// 盒式模糊三遍（横、竖交替），滑动窗口 O(n)。只处理 BGR，alpha 一律写 255（截屏的 alpha 字节没有意义）。
    /// <paramref name="scratch"/> 要和图像一样大；边缘按钳位处理。
    /// </summary>
    public static void Blur(ReadOnlySpan<byte> src, Span<byte> dst, Span<byte> scratch, int w, int h, int radius)
    {
        if (radius < 1) { src.Slice(0, w * h * 4).CopyTo(dst); return; }
        BoxH(src, scratch, w, h, radius);
        BoxV(scratch, dst, w, h, radius);
        for (int i = 1; i < 3; i++)
        {
            BoxH(dst, scratch, w, h, radius);
            BoxV(scratch, dst, w, h, radius);
        }
    }

    static void BoxH(ReadOnlySpan<byte> src, Span<byte> dst, int w, int h, int r)
    {
        int win = 2 * r + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            int sb = 0, sg = 0, sr = 0;
            for (int k = -r; k <= r; k++)
            {
                int i = row + Math.Clamp(k, 0, w - 1) * 4;
                sb += src[i]; sg += src[i + 1]; sr += src[i + 2];
            }
            for (int x = 0; x < w; x++)
            {
                int o = row + x * 4;
                dst[o] = (byte)(sb / win); dst[o + 1] = (byte)(sg / win); dst[o + 2] = (byte)(sr / win); dst[o + 3] = 255;
                int ia = row + Math.Clamp(x + r + 1, 0, w - 1) * 4, ir = row + Math.Clamp(x - r, 0, w - 1) * 4;
                sb += src[ia] - src[ir]; sg += src[ia + 1] - src[ir + 1]; sr += src[ia + 2] - src[ir + 2];
            }
        }
    }

    static void BoxV(ReadOnlySpan<byte> src, Span<byte> dst, int w, int h, int r)
    {
        int win = 2 * r + 1;
        for (int x = 0; x < w; x++)
        {
            int col = x * 4;
            int sb = 0, sg = 0, sr = 0;
            for (int k = -r; k <= r; k++)
            {
                int i = Math.Clamp(k, 0, h - 1) * w * 4 + col;
                sb += src[i]; sg += src[i + 1]; sr += src[i + 2];
            }
            for (int y = 0; y < h; y++)
            {
                int o = y * w * 4 + col;
                dst[o] = (byte)(sb / win); dst[o + 1] = (byte)(sg / win); dst[o + 2] = (byte)(sr / win); dst[o + 3] = 255;
                int ia = Math.Clamp(y + r + 1, 0, h - 1) * w * 4 + col, ir = Math.Clamp(y - r, 0, h - 1) * w * 4 + col;
                sb += src[ia] - src[ir]; sg += src[ia + 1] - src[ir + 1]; sr += src[ia + 2] - src[ir + 2];
            }
        }
    }

    /// <summary>离板沿 insidePx 处的像素，颜色从往中心多少像素远的地方取来。带外为 0。</summary>
    public static double LensShift(double insidePx)
    {
        if (insidePx >= BezelPx || insidePx < 0) return 0;
        return LensPx * Math.Pow(1 - insidePx / BezelPx, LensDecay);
    }

    /// <summary>
    /// 板这一块的像素（BGRA，板大小）：板心是轻模糊的背景原样拷贝；板沿一圈按 <see cref="LensShift"/> 往中心取样，
    /// 取样源是更清晰的边缘副本（越靠外沿占比越大，到带的内沿平滑过渡回轻模糊副本，不留接缝）。
    /// alpha 是圆角矩形轮廓的抗锯齿覆盖度 —— 真正的外形由调用方的 squircle 裁剪决定，这里的轮廓只在角部差亚像素。
    /// <paramref name="plateLeft"/>/<paramref name="plateTop"/> 是板相对截取区域左上角的位置；板可以有一部分落在区域外
    /// （比如收起时嘴唇滑出了屏幕顶），那部分 alpha 写 0，板本身的大小不用跟着裁 —— 位图尺寸在滑动中保持不变。
    /// 结果写进 <paramref name="o"/>（至少 plateW*plateH*4 字节）。
    /// </summary>
    public static void Render(ReadOnlySpan<byte> soft, ReadOnlySpan<byte> rim, int regionW, int regionH,
        int plateLeft, int plateTop, int plateW, int plateH, int radiusPx, Span<byte> o)
    {
        int total = plateW * plateH * 4;
        o.Slice(0, total).Clear();
        double cx = plateW / 2.0, cy = plateH / 2.0;
        double r = Math.Clamp(radiusPx, 0, Math.Min(plateW, plateH) / 2.0);
        double hx = plateW / 2.0 - r, hy = plateH / 2.0 - r;
        double bezel = Math.Min(BezelPx, Math.Min(plateW, plateH) / 2.0);
        // 每帧都要重算：数组从池里借，别在动画/滑动时每秒产生几十次 Gen0 分配。
        var qxArr = ArrayPool<double>.Shared.Rent(plateW);
        var axArr = ArrayPool<double>.Shared.Rent(plateW);
        var signArr = ArrayPool<int>.Shared.Rent(plateW);
        try
        {
            var qx = qxArr.AsSpan(0, plateW);
            var ax = axArr.AsSpan(0, plateW);
            var signX = signArr.AsSpan(0, plateW);
            for (int x = 0; x < plateW; x++)
            {
                qx[x] = Math.Abs(x + 0.5 - cx) - hx;
                ax[x] = Math.Max(qx[x], 0);
                signX[x] = x + 0.5 < cx ? -1 : 1;
            }

            int x0 = Math.Max(0, -plateLeft), x1 = Math.Min(plateW, regionW - plateLeft);
            int y0 = Math.Max(0, -plateTop), y1 = Math.Min(plateH, regionH - plateTop);
            for (int y = y0; y < y1; y++)
            {
                double qy = Math.Abs(y + 0.5 - cy) - hy;
                double ay = Math.Max(qy, 0);
                int signY = y + 0.5 < cy ? -1 : 1;
                int row = y * plateW * 4;
                int softRow = (plateTop + y) * regionW * 4 + plateLeft * 4;
                for (int x = x0; x < x1; x++)
                {
                    double outside = Math.Sqrt(ax[x] * ax[x] + ay * ay) + Math.Min(Math.Max(qx[x], qy), 0) - r;
                    double a = 0.5 - outside;
                    int oi = row + x * 4;
                    if (a <= 0) continue;
                    double inside = -outside;
                    int si = softRow + x * 4;
                    if (inside >= bezel)
                    {
                        o[oi] = soft[si]; o[oi + 1] = soft[si + 1]; o[oi + 2] = soft[si + 2];
                    }
                    else
                    {
                        double t = Math.Max(inside, 0) / bezel;
                        double m = LensPx * Math.Pow(1 - t, LensDecay);
                        double nx, ny;
                        if (ax[x] > 0 || ay > 0)
                        {
                            double len = Math.Sqrt(ax[x] * ax[x] + ay * ay);
                            nx = signX[x] * ax[x] / len; ny = signY * ay / len;
                        }
                        else if (qx[x] > qy) { nx = signX[x]; ny = 0; }
                        else { nx = 0; ny = signY; }
                        // 像素中心的区域坐标，往板中心挪 m：最外沿看到的是板内的内容被"拉"到边上（凸透镜放大）。
                        double px = plateLeft + x + 0.5 - nx * m, py = plateTop + y + 0.5 - ny * m;
                        Sample(rim, regionW, regionH, px, py, out double rb, out double rg, out double rr);
                        double w = 1 - t;
                        o[oi] = ToByte(rb * w + soft[si] * (1 - w));
                        o[oi + 1] = ToByte(rg * w + soft[si + 1] * (1 - w));
                        o[oi + 2] = ToByte(rr * w + soft[si + 2] * (1 - w));
                    }
                    o[oi + 3] = ToByte(a * 255);
                }
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(qxArr);
            ArrayPool<double>.Shared.Return(axArr);
            ArrayPool<int>.Shared.Return(signArr);
        }
    }

    /// <summary>区域 <paramref name="area"/>（相对图像左上角）内的平均色，隔行隔列取点；超出图像的部分忽略。</summary>
    public static (double R, double G, double B) Mean(ReadOnlySpan<byte> px, int w, int h, RECT area)
    {
        int left = Math.Max(area.Left, 0), right = Math.Min(area.Right, w);
        int top = Math.Max(area.Top, 0), bottom = Math.Min(area.Bottom, h);
        double rr = 0, gg = 0, bb = 0;
        long n = 0;
        for (int y = top; y < bottom; y += 2)
        {
            for (int x = left; x < right; x += 4)
            {
                int i = (y * w + x) * 4;
                bb += px[i]; gg += px[i + 1]; rr += px[i + 2]; n++;
            }
        }
        return n == 0 ? (0, 0, 0) : (rr / n, gg / n, bb / n);
    }

    /// <summary>
    /// 两次探测（同一块区域，非排他截屏）比出来的"动了多少"：能露出背后内容的像素（本板之外，留出抗锯齿边和贴身的
    /// 阴影；再挖掉 <paramref name="masked"/> —— 别的玻璃面，比如让位到 Dock 下面的灵动岛，相对区域左上角、已含余量）
    /// 按 <see cref="BlockPx"/> 见方分块，每块算平均每通道绝对差，取**最大的那一块**。不能看整圈的平均：一根 16px 宽
    /// 的动条在一千多像素宽的一圈里被平均掉，背后明明在动却判成没动（2026-12-19 harness 实测）。隔行隔列取样。
    /// </summary>
    public static double ChangeScore(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int w, int h, RECT plate, ReadOnlySpan<RECT> masked) =>
        BlockMax(a, b, w, h, plate, masked, null);

    /// <summary>一块区域（相对图像左上角）里变得最多的那个小块：用来判断"玻璃底下到底换没换"。</summary>
    public static double RegionScore(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int w, int h, RECT area) =>
        BlockMax(a, b, w, h, default, [], area);

    static double BlockMax(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int w, int h, RECT plate, ReadOnlySpan<RECT> masked, RECT? only)
    {
        int columns = (w + BlockPx - 1) / BlockPx;
        int blocks = columns * ((h + BlockPx - 1) / BlockPx);
        var sums = ArrayPool<long>.Shared.Rent(blocks);
        var counts = ArrayPool<int>.Shared.Rent(blocks);
        try
        {
            Array.Clear(sums, 0, blocks);
            Array.Clear(counts, 0, blocks);
            int allowance = OutlineAllowancePx;
            bool hasPlate = plate.Width > 0 && plate.Height > 0;
            for (int y = 0; y < h; y += 2)
            {
                if (only is { } o && (y < o.Top || y >= o.Bottom)) continue;
                bool inRows = hasPlate && y >= plate.Top - allowance && y < plate.Bottom + allowance;
                bool maskedRow = false;
                foreach (var m in masked)
                {
                    if (y >= m.Top && y < m.Bottom) { maskedRow = true; break; }
                }
                for (int x = y & 2; x < w; x += 2)
                {
                    if (only is { } o2 && (x < o2.Left || x >= o2.Right)) continue;
                    if (inRows && x >= plate.Left - allowance && x < plate.Right + allowance) continue;
                    if (maskedRow)
                    {
                        bool skip = false;
                        foreach (var m in masked)
                        {
                            if (x >= m.Left && x < m.Right) { skip = true; break; }
                        }
                        if (skip) continue;
                    }
                    int i = (y * w + x) * 4;
                    int block = y / BlockPx * columns + x / BlockPx;
                    sums[block] += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
                    counts[block]++;
                }
            }
            double best = 0;
            for (int k = 0; k < blocks; k++)
            {
                // 取样点太少的块（被板和别的玻璃面切剩的边角）不算数。
                if (counts[k] >= 8) best = Math.Max(best, (double)sums[k] / (counts[k] * 3));
            }
            return best;
        }
        finally
        {
            ArrayPool<long>.Shared.Return(sums);
            ArrayPool<int>.Shared.Return(counts);
        }
    }

    public static bool IsMoving(double score) => score > MovingScore;

    static byte ToByte(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)Math.Round(v);

    /// <summary>双线性取样；坐标是区域坐标（像素 i 占 [i, i+1)）。</summary>
    static void Sample(ReadOnlySpan<byte> img, int w, int h, double x, double y, out double b, out double g, out double r)
    {
        x = Math.Clamp(x, 0.5, w - 0.5);
        y = Math.Clamp(y, 0.5, h - 0.5);
        int x0 = (int)(x - 0.5), y0 = (int)(y - 0.5);
        double u = x - 0.5 - x0, v = y - 0.5 - y0;
        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
        int i00 = (y0 * w + x0) * 4, i10 = (y0 * w + x1) * 4, i01 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;
        double w00 = (1 - u) * (1 - v), w10 = u * (1 - v), w01 = (1 - u) * v, w11 = u * v;
        b = img[i00] * w00 + img[i10] * w10 + img[i01] * w01 + img[i11] * w11;
        g = img[i00 + 1] * w00 + img[i10 + 1] * w10 + img[i01 + 1] * w01 + img[i11 + 1] * w11;
        r = img[i00 + 2] * w00 + img[i10 + 2] * w10 + img[i01 + 2] * w01 + img[i11 + 2] * w11;
    }
}

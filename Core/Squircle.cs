using System.Windows;
using System.Windows.Media;

namespace MacDock.Core;

/// <summary>
/// Apple 的连续圆角（continuous corner / squircle）—— 和 SwiftUI / UIKit 的
/// <c>RoundedCornerStyle.continuous</c>（Core Animation 的 <c>CALayerCornerCurve.continuous</c>）是同一族曲线。
///
/// 数据来源（两套独立逆向 + 一份 2026 年对 SwiftUI 公开 CGPath 的复刻，常数一致）：
///   - PaintCode 从 iOS 7 的 <c>UIBezierPath</c> 逆向出的系数表
///     https://www.paintcodeapp.com/news/code-for-ios-7-rounded-rectangles
///   - Liam Rosenfeld 用 CGPath 逐点反解出的常数（r = 45% 时与 macOS 图标轮廓误差 0 像素）
///     https://liamrosenfeld.com/posts/apple_icon_quest
///   - cuberoot.me 对 SwiftUI 27 导出路径的复刻，含「空间不够时按轴压缩」的规则
///     https://cuberoot.me/dev/continuous-corners
///
/// 三个容易做错的点：
///
/// 1. **不是超椭圆**。拿 |x/a|^n + |y/b|^n = 1（n≈5）采样出来只是形状近似，相同半径下明显偏方。
///    真身是每个角 3 段三次贝塞尔的固定系数。
///
/// 2. **半径上限是 min(w,h)/2，不是 min(w,h)/2/1.528665**。1.528665 只是「过渡段占用多长」，
///    不是半径的除数。空间不够时正确的做法是把过渡段压缩（曲线向圆弧退化），而不是把半径截断 ——
///    截断会让「半径再调大」完全失效，板子永远停在同一个圆角上。
///
/// 3. **压缩按轴独立算**。Dock 玻璃板是 1300×44 这种长条，只有短轴方向吃紧；
///    长轴方向照旧用完整的 squircle 系数。
/// </summary>
internal static class Squircle
{
    /// <summary>过渡段长度相对半径的比例。u = 1（空间充足）时所有系数回到 Apple 的原始值。</summary>
    public const double K = 1.52866483;

    // 中间段与角点的固定归一化系数（乘半径使用），三个来源一致。
    const double I = 0.07491139;   // 0.074911
    const double D = 0.63149379;   // 0.631494
    const double N = 0.16905956;   // 0.169060
    const double Q = 0.37282383;   // 0.372824

    /// <summary>
    /// 单轴的空间分配：<paramref name="half"/> 是这条轴上从角到中线的长度。
    /// 空间充足（half/r ≥ K）时 e = K、a/b 取 Apple 原值；吃紧时 e 收缩，a/b 线性插值到圆弧近似值。
    ///
    /// u 必须归一化到 **e 的实际区间** [1, K]：r 到 half 时 e = 1（胶囊，退化成正圆），
    /// 这时 u 要正好是 0。早前写成 <c>u = e / K</c> 只把 u 压到 0.65，插值出来的 a 会大于 e ——
    /// 起点控制点跑到起点外侧，曲线先外凸再折回，那就是"圆角不自然"的来源。
    ///
    /// u = 0 时 a/b 落到 0.96 / 0.82（cuberoot 给的端点值）。实测这两点把角部压成"三段贝塞尔
    /// 拟合的四分之一圆"：到圆心距离最大偏差 0.0042r（玻璃板 r=19 时约 0.08 DIP），
    /// 端点精确落在 (0, r)/(r, 0) 上，所以压缩到胶囊时端头不会变形。
    /// </summary>
    static (double e, double a, double b) Axis(double half, double r)
    {
        double e = Math.Min(half / r, K);
        double u = (e - 1) / (K - 1);
        double a = 1.08849 * u + 0.96 * (1 - u);
        double b = 0.868407 * u + 0.82 * (1 - u);
        return (e, a, b);
    }

    public static Geometry Create(Rect rect, double radius)
    {
        // 真正的最紧约束是「半径不能超过短边的一半」—— 超过就没有直边可放了，曲线自己会退化。
        double r = Math.Clamp(radius, 0, Math.Min(rect.Width, rect.Height) / 2);

        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            if (r <= 0.5)
            {
                ctx.BeginFigure(new Point(rect.X, rect.Y), true, true);
                ctx.LineTo(new Point(rect.Right, rect.Y), true, false);
                ctx.LineTo(new Point(rect.Right, rect.Bottom), true, false);
                ctx.LineTo(new Point(rect.X, rect.Bottom), true, false);
                geo.Freeze();
                return geo;
            }

            var (ex, ax, bx) = Axis(rect.Width / 2, r);
            var (ey, ay, by) = Axis(rect.Height / 2, r);

            Point TL(double x, double y) => new(rect.X + x * r, rect.Y + y * r);
            Point TR(double x, double y) => new(rect.Right - x * r, rect.Y + y * r);
            Point BR(double x, double y) => new(rect.Right - x * r, rect.Bottom - y * r);
            Point BL(double x, double y) => new(rect.X + x * r, rect.Bottom - y * r);

            // 顺时针：上边 → 右上 → 右边 → 右下 → 下边 → 左下 → 左边 → 左上。
            // 每个角 3 段贝塞尔：横轴段 → 中间段 → 纵轴段；横轴段用 (ex, ax, bx)，纵轴段用 (ey, ay, by)。
            ctx.BeginFigure(TL(ex, 0), true, true);
            ctx.LineTo(TR(ex, 0), true, false);

            ctx.BezierTo(TR(ax, 0), TR(bx, 0), TR(D, I), true, false);
            ctx.BezierTo(TR(Q, N), TR(N, Q), TR(I, D), true, false);
            ctx.BezierTo(TR(0, by), TR(0, ay), TR(0, ey), true, false);

            ctx.LineTo(BR(0, ey), true, false);

            ctx.BezierTo(BR(0, ay), BR(0, by), BR(I, D), true, false);
            ctx.BezierTo(BR(N, Q), BR(Q, N), BR(D, I), true, false);
            ctx.BezierTo(BR(bx, 0), BR(ax, 0), BR(ex, 0), true, false);

            ctx.LineTo(BL(ex, 0), true, false);

            ctx.BezierTo(BL(bx, 0), BL(ax, 0), BL(D, I), true, false);
            ctx.BezierTo(BL(Q, N), BL(N, Q), BL(I, D), true, false);
            ctx.BezierTo(BL(0, by), BL(0, ay), BL(0, ey), true, false);

            ctx.LineTo(TL(0, ey), true, false);

            ctx.BezierTo(TL(0, by), TL(0, ay), TL(I, D), true, false);
            ctx.BezierTo(TL(N, Q), TL(Q, N), TL(D, I), true, false);
            ctx.BezierTo(TL(ax, 0), TL(bx, 0), TL(ex, 0), true, false);
        }
        geo.Freeze();
        return geo;
    }
}

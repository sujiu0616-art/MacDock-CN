using System.Windows;
using System.Windows.Media;

namespace MacDock.Core;

/// <summary>
/// Apple 的连续圆角（continuous corner / squircle）。
///
/// **不是参数方程采样的超椭圆**（我上一版那么写过，形状看着更方，是错的近似）。
/// 真身是 PaintCode 从 iOS 7 的 UIBezierPath 里逆向出来的固定贝塞尔系数，
/// 后被确认与 iOS 13 的 <c>CALayerCornerCurve.continuous</c> 输出一致：
///
///   半径上限 = min(w, h) / 2 / 1.52866483
///   所有控制点坐标都是「系数 × 上限半径」，相对四个角展开
///
/// 常数 1.52866483 是这套曲线的核心 —— 换成别的值曲线就散了。
/// Apple 平台上连续圆角**只有半径一个参数**，没有 Figma 那种 smoothing 滑杆。
///
/// 参考：
///   https://www.paintcodeapp.com/news/code-for-ios-7-rounded-rectangles
///   https://stackoverflow.com/revisions/1f6bec6f-0052-45b8-a4ce-64fa8cc6aa69/view-source
/// </summary>
internal static class Squircle
{
    /// <summary>Apple 连续圆角的归一化系数：半径上限 = 短边 / 2 / 这个值。</summary>
    public const double K = 1.52866483;

    public static Geometry Create(Rect rect, double radius)
    {
        double limit = Math.Min(rect.Width, rect.Height) / 2 / K;
        double r = Math.Clamp(radius, 0, limit);

        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            Point TL(double x, double y) => new(rect.X + x * r, rect.Y + y * r);
            Point TR(double x, double y) => new(rect.Right - x * r, rect.Y + y * r);
            Point BR(double x, double y) => new(rect.Right - x * r, rect.Bottom - y * r);
            Point BL(double x, double y) => new(rect.X + x * r, rect.Bottom - y * r);

            if (r <= 0.5)
            {
                ctx.BeginFigure(new Point(rect.X, rect.Y), true, true);
                ctx.LineTo(new Point(rect.Right, rect.Y), true, false);
                ctx.LineTo(new Point(rect.Right, rect.Bottom), true, false);
                ctx.LineTo(new Point(rect.X, rect.Bottom), true, false);
                geo.Freeze();
                return geo;
            }

            ctx.BeginFigure(TL(1.52866483, 0.00000000), true, true);

            // 上边
            ctx.LineTo(TR(1.52866471, 0.00000000), true, false);

            // 右上角
            ctx.BezierTo(TR(1.08849323, 0.00000000), TR(0.86840689, 0.00000000), TR(0.66993427, 0.06549600), true, false);
            ctx.LineTo(TR(0.63149399, 0.07491100), true, false);
            ctx.BezierTo(TR(0.37282392, 0.16905899), TR(0.16906013, 0.37282401), TR(0.07491176, 0.63149399), true, false);
            ctx.BezierTo(TR(0.00000000, 0.86840701), TR(0.00000000, 1.08849299), TR(0.00000000, 1.52866483), true, false);

            // 右边
            ctx.LineTo(BR(0.00000000, 1.52866471), true, false);

            // 右下角
            ctx.BezierTo(BR(0.00000000, 1.08849323), BR(0.00000000, 0.86840689), BR(0.06549569, 0.66993493), true, false);
            ctx.LineTo(BR(0.07491111, 0.63149399), true, false);
            ctx.BezierTo(BR(0.16905883, 0.37282392), BR(0.37282392, 0.16905883), BR(0.63149399, 0.07491111), true, false);
            ctx.BezierTo(BR(0.86840689, 0.00000000), BR(1.08849323, 0.00000000), BR(1.52866471, 0.00000000), true, false);

            // 下边
            ctx.LineTo(BL(1.52866483, 0.00000000), true, false);

            // 左下角
            ctx.BezierTo(BL(1.08849299, 0.00000000), BL(0.86840701, 0.00000000), BL(0.66993397, 0.06549569), true, false);
            ctx.LineTo(BL(0.63149399, 0.07491111), true, false);
            ctx.BezierTo(BL(0.37282401, 0.16905883), BL(0.16906001, 0.37282392), BL(0.07491100, 0.63149399), true, false);
            ctx.BezierTo(BL(0.00000000, 0.86840689), BL(0.00000000, 1.08849323), BL(0.00000000, 1.52866471), true, false);

            // 左边
            ctx.LineTo(TL(0.00000000, 1.52866483), true, false);

            // 左上角
            ctx.BezierTo(TL(0.00000000, 1.08849299), TL(0.00000000, 0.86840701), TL(0.06549600, 0.66993397), true, false);
            ctx.LineTo(TL(0.07491100, 0.63149399), true, false);
            ctx.BezierTo(TL(0.16906001, 0.37282401), TL(0.37282401, 0.16906001), TL(0.63149399, 0.07491100), true, false);
            ctx.BezierTo(TL(0.86840701, 0.00000000), TL(1.08849299, 0.00000000), TL(1.52866483, 0.00000000), true, false);
        }
        geo.Freeze();
        return geo;
    }
}

using System.Windows;
using System.Windows.Media;

namespace MacDock.Core;

/// <summary>
/// Apple 风格的超椭圆圆角（squircle）。
///
/// WPF 的 <c>RectangleGeometry(rect, rx, ry)</c> 画的是**圆弧**：半径对，但曲率在
/// 直边与圆角的交界处是突变的，所以看上去"有点鼓、不像 Apple"。
/// Apple 的图标和面板用的是超椭圆 <c>|x/a|^n + |y/b|^n = 1</c>，经验值 n ≈ 5
/// （Figma 的 cornerSmoothing = 0.6 对应的也是这个形状）。
///
/// 这里按参数方程逐点采样，每角 steps 段折线 —— 在 1000px 级别的板子上，
/// 12 段已经看不出多边形感，而且比手写 8 段贝塞尔更好调。
/// </summary>
internal static class Squircle
{
    /// <summary>Apple 用的经验指数，越大越"方"。</summary>
    public const double N = 5.0;

    /// <summary>生成圆角矩形的超椭圆轮廓。radius 会被夹到短边的一半以内。</summary>
    public static Geometry Create(Rect r, double radius, int stepsPerCorner = 12)
    {
        double x0 = r.Left, y0 = r.Top, x1 = r.Right, y1 = r.Bottom;
        double rr = Math.Clamp(radius, 0, Math.Min(r.Width, r.Height) / 2);
        double e = 2.0 / N;   // 0.4

        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            if (rr <= 0.5)
            {
                ctx.BeginFigure(new Point(x0, y0), true, true);
                ctx.LineTo(new Point(x1, y0), true, false);
                ctx.LineTo(new Point(x1, y1), true, false);
                ctx.LineTo(new Point(x0, y1), true, false);
            }
            else
            {
                // 顺时针：上边 → 右上角 → 右边 → 右下角 → 下边 → 左下角 → 左边 → 左上角
                ctx.BeginFigure(new Point(x0 + rr, y0), true, true);
                ctx.LineTo(new Point(x1 - rr, y0), true, false);

                for (int i = 1; i <= stepsPerCorner; i++)
                {
                    double t = Math.PI / 2 * i / stepsPerCorner;
                    ctx.LineTo(new Point(
                        x1 - rr + rr * Math.Pow(Math.Sin(t), e),
                        y0 + rr - rr * Math.Pow(Math.Cos(t), e)), true, false);
                }

                ctx.LineTo(new Point(x1, y1 - rr), true, false);

                for (int i = 1; i <= stepsPerCorner; i++)
                {
                    double t = Math.PI / 2 * i / stepsPerCorner;
                    ctx.LineTo(new Point(
                        x1 - rr + rr * Math.Pow(Math.Cos(t), e),
                        y1 - rr + rr * Math.Pow(Math.Sin(t), e)), true, false);
                }

                ctx.LineTo(new Point(x0 + rr, y1), true, false);

                for (int i = 1; i <= stepsPerCorner; i++)
                {
                    double t = Math.PI / 2 * i / stepsPerCorner;
                    ctx.LineTo(new Point(
                        x0 + rr - rr * Math.Pow(Math.Sin(t), e),
                        y1 - rr + rr * Math.Pow(Math.Cos(t), e)), true, false);
                }

                ctx.LineTo(new Point(x0, y0 + rr), true, false);

                for (int i = 1; i <= stepsPerCorner; i++)
                {
                    double t = Math.PI / 2 * i / stepsPerCorner;
                    ctx.LineTo(new Point(
                        x0 + rr - rr * Math.Pow(Math.Cos(t), e),
                        y0 + rr - rr * Math.Pow(Math.Sin(t), e)), true, false);
                }
            }
        }
        geo.Freeze();
        return geo;
    }
}

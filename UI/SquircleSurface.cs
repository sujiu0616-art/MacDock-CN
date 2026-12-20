using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// 带连续圆角（<see cref="Squircle"/>）的 <see cref="Border"/> 替代品。
///
/// 项目规则：**所有圆角一律用 <see cref="Squircle.Create"/> 的 Apple continuous 曲线**，
/// 不用 WPF <c>Border.CornerRadius</c> / <c>DrawRoundedRectangle</c> 的圆弧角——
/// 圆弧和同一半径的 squircle 观感不同（squircle 更饱满、起弯更缓），
/// 混用会让菜单、卡片、输入框、托盘菜单、启动台看起来不是同一套设计。
/// </summary>
internal class SquircleSurface : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(SquircleSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        nameof(BorderBrush), typeof(Brush), typeof(SquircleSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderThicknessProperty = DependencyProperty.Register(
        nameof(BorderThickness), typeof(Thickness), typeof(SquircleSurface),
        new FrameworkPropertyMetadata(new Thickness(0), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(SquircleSurface),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(
        nameof(Padding), typeof(Thickness), typeof(SquircleSurface),
        new FrameworkPropertyMetadata(new Thickness(0), FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public Thickness BorderThickness { get => (Thickness)GetValue(BorderThicknessProperty); set => SetValue(BorderThicknessProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

    static double Horizontal(Thickness t) => t.Left + t.Right;
    static double Vertical(Thickness t) => t.Top + t.Bottom;

    protected override Size MeasureOverride(Size constraint)
    {
        var border = BorderThickness;
        var pad = Padding;
        double dx = Horizontal(border) + Horizontal(pad);
        double dy = Vertical(border) + Vertical(pad);
        if (Child is null) return new Size(dx, dy);
        double maxW = constraint.Width == double.PositiveInfinity ? double.PositiveInfinity : Math.Max(0, constraint.Width - dx);
        double maxH = constraint.Height == double.PositiveInfinity ? double.PositiveInfinity : Math.Max(0, constraint.Height - dy);
        Child.Measure(new Size(maxW, maxH));
        return new Size(Child.DesiredSize.Width + dx, Child.DesiredSize.Height + dy);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is { } child)
        {
            var border = BorderThickness;
            var pad = Padding;
            double x = border.Left + pad.Left;
            double y = border.Top + pad.Top;
            double w = Math.Max(0, finalSize.Width - x - border.Right - pad.Right);
            double h = Math.Max(0, finalSize.Height - y - border.Bottom - pad.Bottom);
            child.Arrange(new Rect(x, y, w, h));
        }
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var rect = new Rect(0, 0, w, h);
        double radius = Math.Max(0, Radius);
        if (Background is { } background)
            dc.DrawGeometry(background, null, Squircle.Create(rect, radius));

        var border = BorderThickness;
        double thickness = Math.Max(Math.Max(border.Left, border.Right), Math.Max(border.Top, border.Bottom));
        if (BorderBrush is { } brush && thickness > 0)
        {
            var inset = new Rect(thickness / 2, thickness / 2, Math.Max(0, w - thickness), Math.Max(0, h - thickness));
            var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, Squircle.Create(inset, Math.Max(0, radius - thickness / 2)));
        }
    }
}

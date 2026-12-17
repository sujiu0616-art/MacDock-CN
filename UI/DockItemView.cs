using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// The visuals of one dock entry: the icon, the pressed shade and the running-app dot,
/// or the thin line of a separator.
/// </summary>
internal sealed class DockItemView
{
    readonly Image? _image;
    readonly ScaleTransform _iconScale = new(1, 1);
    readonly ScaleTransform _shadeScale = new(1, 1);
    double _iconBase;   // 图标元素的固定边长（放大到最大时的大小）
    readonly Rectangle? _shade;
    readonly Ellipse? _dot;
    readonly Rectangle? _line;

    public DockItemView(DockItem item)
    {
        Item = item;
        if (item.Kind == DockItemKind.Separator)
        {
            _line = new Rectangle { IsHitTestVisible = false };
            Refresh();
            return;
        }

        _image = new Image
        {
            Source = item.Icon,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = _iconScale,
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        // Darkens only the icon's own pixels while pressed, like the Dock.
        _shade = new Rectangle
        {
            Fill = Brushes.Black,
            Opacity = 0.38,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _shade.RenderTransformOrigin = new Point(0, 0);
        _shade.RenderTransform = _shadeScale;
        if (item.Icon is not null) _shade.OpacityMask = new ImageBrush(item.Icon) { Stretch = Stretch.Uniform };

        _dot = new Ellipse { IsHitTestVisible = false };
        Refresh();
    }

    public DockItem Item { get; }

    BitmapScalingMode _scaling = BitmapScalingMode.HighQuality;

    /// <summary>
    /// 图标在放大/呼吸动画进行时用线性采样，动画停下立刻切回高质量。
    ///
    /// 官方文档点名的掉帧主因就是这里：动画化位图缩放时，默认的高质量重采样（Fant）
    /// 会吃掉足够多的算力把帧率拖下去。静止帧人眼要求高（图标要锐），而缩放中的过渡帧
    /// 在 18% 的幅度内两种采样的差别看不出来 —— 所以按"动画中/静止"切换，观感一点不变。
    /// </summary>
    public void SetAnimatedScaling(bool animated)
    {
        if (_image is null) return;
        var mode = animated ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality;
        if (mode == _scaling) return;
        _scaling = mode;
        RenderOptions.SetBitmapScalingMode(_image, mode);
    }

    /// <summary>图标元素的固定边长：放大动画只改 ScaleTransform，不再每帧改 Width/Height。</summary>
    public void SetIconBase(double size)
    {
        if (_image is null || size <= 0) return;
        if (Math.Abs(size - _iconBase) < 0.01) return;
        _iconBase = size;
        _image.Width = size;
        _image.Height = size;
        _shade!.Width = size;
        _shade.Height = size;
    }

    public void AddTo(Panel panel)
    {
        foreach (var e in Elements()) panel.Children.Add(e);
    }

    public void RemoveFrom(Panel panel)
    {
        foreach (var e in Elements()) panel.Children.Remove(e);
    }

    /// <param name="main">The icon rectangle, or the separator line.</param>
    public void Arrange(Rect main, Rect dot, double opacity)
    {
        if (_line is not null)
        {
            Place(_line, main);
            _line.Opacity = opacity;
            return;
        }
        PlaceScaled(_image!, _iconScale, main);
        PlaceScaled(_shade!, _shadeScale, main);
        Place(_dot!, dot);
        _image!.Opacity = opacity;
        _dot!.Opacity = opacity;
    }

    /// <summary>Draws above the other icons (the one being dragged).</summary>
    public void SetTopmost(bool topmost)
    {
        foreach (var e in Elements()) Panel.SetZIndex(e, topmost ? 500 : 0);
    }

    public void SetPressed(bool pressed)
    {
        if (_shade is not null) _shade.Visibility = pressed ? Visibility.Visible : Visibility.Collapsed;
    }

    // Refresh runs for every icon whenever a window opens, closes or comes to the front: no new brushes each time.
    static readonly Brush LineDark = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    static readonly Brush LineLight = Frozen(Color.FromArgb(0x3D, 0x00, 0x00, 0x00));
    // Running dot: white 55% on the dark glass, black 45% on the light one, never outlined.
    static readonly Brush DotDark = Frozen(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
    static readonly Brush DotLight = Frozen(Color.FromArgb(0x73, 0x00, 0x00, 0x00));

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public void Refresh()
    {
        if (_line is not null)
        {
            // Separator slots remain for spacing, but no vertical rule is drawn in the Dock.
            _line.Visibility = Visibility.Collapsed;
            return;
        }
        if (!ReferenceEquals(_image!.Source, Item.Icon))
        {
            _image.Source = Item.Icon;
            _shade!.OpacityMask = Item.Icon is null ? null : new ImageBrush(Item.Icon) { Stretch = Stretch.Uniform };
        }
        _dot!.Visibility = Item.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        _dot.Fill = Theme.IsDark ? DotDark : DotLight;
    }

    IEnumerable<UIElement> Elements()
    {
        if (_line is not null)
        {
            yield return _line;
            yield break;
        }
        yield return _image!;
        yield return _shade!;
        yield return _dot!;
    }

    /// <summary>左上角对齐 + 等比缩放：只写合成属性，不触发布局。</summary>
    void PlaceScaled(FrameworkElement e, ScaleTransform scale, Rect r)
    {
        Canvas.SetLeft(e, r.X);
        Canvas.SetTop(e, r.Y);
        double s = _iconBase > 0 ? Math.Max(0, r.Width) / _iconBase : 1;
        scale.ScaleX = s;
        scale.ScaleY = s;
    }

    static void Place(FrameworkElement e, Rect r)
    {
        Canvas.SetLeft(e, r.X);
        Canvas.SetTop(e, r.Y);
        e.Width = Math.Max(0, r.Width);
        e.Height = Math.Max(0, r.Height);
    }
}

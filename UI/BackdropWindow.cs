using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;
// System.IO 的隐式 using 也在作用域里，Path 会撞名
using Path = System.Windows.Shapes.Path;

namespace MacDock.UI;

/// <summary>
/// The frosted plate behind the icons, together with its 1px rim and its soft shadow.
///
/// 玻璃、描边、阴影**必须同一个窗口**：早先描边和阴影画在 Dock 主窗口的 Canvas 上，玻璃是这里的
/// 独立分层窗口，两者靠两次 ShowWindow 分别开关。DWM 合成不看我们的顺序，于是"主窗口已经画了阴影、
/// 玻璃还没出来"或"玻璃已经藏了、阴影还在"的那几帧会露在屏幕上 —— 用户看到的就是一条黑边、
/// 而 Dock 本身没有出现。搬进同一个窗口后，三者只有一次可见性切换，物理上不可能错开。
///
/// It is a <b>layered</b> window (per-pixel alpha) rather than the non-layered one the OS blur needed:
/// a layered window can be clipped to a rounded outline by WPF, so the plate's corners are antialiased.
/// The previous version was cut to a window region (<c>SetWindowRgn</c>), whose edges are hard —
/// under the Dock's 1px rim you could see the stair-steps, which is what made the glass edge look rough.
/// Nothing is lost by going layered: the plate paints its own blurred crop of the wallpaper
/// (its own blurred crop of the wallpaper), so it never needed the OS backdrop.
///
/// 窗口矩形 = 玻璃板矩形 **外扩阴影带宽**；板在窗口内的位置由 <see cref="SetPlate"/> 决定。
/// 外扩量随 Dock 贴的屏幕边变化（顶部 Dock 上沿不外扩，否则阴影会漏到板上面）。
/// </summary>
internal sealed class BackdropWindow : Window
{
    /// <summary>最外圈阴影带宽（DIU）。窗口按它外扩，阴影才有地方画。</summary>
    const double ShadowBand = 7;

    // 三层叠加：外圈最宽最淡、内圈最窄最深 → 不用 BlurEffect 也能得到自然衰减，
    // 单层同 alpha 的环一旦看边角就是一整圈"相框"。
    // 三层都用 squircle Path 而不是 Border：Border 的 CornerRadius 是圆弧，角上会和玻璃板错位。
    static readonly double[] ShadowBands = { ShadowBand, ShadowBand * 0.62, ShadowBand * 0.3 };
    static readonly double[] ShadowAlphas = { 0.32, 0.55, 1.0 };
    /// <summary>描边中线内缩量：0.5 DIU 让 1px 线落在整像素上。</summary>
    const double RimInset = 0.5;

    readonly Canvas _root = new();
    /// <summary>整块板（玻璃+描边+阴影）在窗口内的平移量。收起/展开只动它 —— 窗口本身尺寸不动。</summary>
    readonly TranslateTransform _slide = new();
    /// <summary>开机滑入动画挂在这一层，和日常的 <see cref="_slide"/> 互不打架。</summary>
    readonly Grid _outer = new();
    readonly Border _tint = new();
    readonly Path _rim = new()
    {
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
        StrokeThickness = 1,
        StrokeLineJoin = PenLineJoin.Round,
    };
    readonly Path[] _shadows =
    {
        new Path { IsHitTestVisible = false, Visibility = Visibility.Collapsed, StrokeLineJoin = PenLineJoin.Round },
        new Path { IsHitTestVisible = false, Visibility = Visibility.Collapsed, StrokeLineJoin = PenLineJoin.Round },
        new Path { IsHitTestVisible = false, Visibility = Visibility.Collapsed, StrokeLineJoin = PenLineJoin.Round },
    };

    bool _visible = true;
    bool _edgesShown;
    /// <summary>板已经整块藏起来了。收起后 UpdateFrame 仍可能被动画驱动，这条短路省掉每帧的可见性写入。</summary>
    bool _hidden;
    /// <summary>上次排版用的几何输入。一样就整段跳过：呼吸时板宽每帧都在变，几何重建是这套动画里最贵的一笔。</summary>
    RECT _lastPlate;
    int _lastRadiusPx = -1;
    double _lastScale = -1;
    DockEdge _lastEdge = (DockEdge)(-1);
    /// <summary>上次写进 SetWindowPos 的窗口矩形（含阴影外扩），只在这上面去重。</summary>
    RECT _lastWindow = new(-32768, -32768, -32768, -32768);
    /// <summary>窗口宽度的下限（只增）。放大/呼吸时板变宽不回缩，避免每帧重建表面。</summary>
    int _winWidthPx;

    /// <summary>图标集合变了（增删固定项、运行项出现/消失）：允许窗口重新收缩到实际需要的宽度。</summary>
    public void ResetPlateWidth()
    {
        _winWidthPx = 0;
        _lastWindow = new RECT(-32768, -32768, -32768, -32768);
    }

    public BackdropWindow()
    {
        Title = "MacDock Backdrop";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Width = 10;
        Height = 10;

        // 玻璃在下，阴影/描边压在上面：阴影本来就落在板外的带子里，不会盖住玻璃；
        // 描边要压住玻璃边缘那一像素的高光。
        _root.Children.Add(_tint);
        foreach (var layer in _shadows) _root.Children.Add(layer);
        _root.Children.Add(_rim);
        _root.RenderTransform = _slide;
        _outer.Children.Add(_root);
        Content = _outer;
    }

    public IntPtr Handle { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        MakeToolWindow(Handle);
        DpiChanged += (_, _) => _lastScale = -1;   // 缩放变了，DIU 几何要整段重算
        ApplyTheme();
    }

    /// <summary>
    /// 摆放玻璃板（物理像素），并把描边与阴影按同一条 squircle 画在它外面。
    /// <paramref name="edges"/> 为 false 时只画玻璃（拖动中被拖图标的槽位会关闭、板随之缩窄，
    /// 这时候阴影跟着重排会和玻璃差一帧，用户截图抓到过"露出半截深色"）。
    /// <paramref name="slideDiu"/> 是收起/展开时整块板沿"离开屏幕"方向的位移量（DIU）：
    /// 只改内容变换，窗口矩形保持静止 —— 每帧改分层窗口的尺寸都要重建整块表面，
    /// 那是收起动画一顿一顿的来源。
    /// </summary>
    public void SetPlate(RECT platePx, int radiusPx, DockEdge edge, bool edges, double slideDiu)
    {
        if (Handle == IntPtr.Zero) return;
        bool show = platePx.Width > 0 && platePx.Height > 0;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;

        // 滑动量每帧都在变，必须放在几何缓存之前 —— 缓存只拦"重排"，不拦平移。
        _slide.X = edge switch { DockEdge.Left => -slideDiu, DockEdge.Right => slideDiu, _ => 0 };
        _slide.Y = edge switch { DockEdge.Top => -slideDiu, DockEdge.Bottom => slideDiu, _ => 0 };

        // 窗口要装下阴影：按最外圈带宽外扩，方向取决于 Dock 贴哪条边。
        int bandPx = (int)Math.Ceiling(ShadowBand * scale);
        int upPx = edge is DockEdge.Bottom or DockEdge.Top ? 0 : bandPx;
        int downPx = edge == DockEdge.Top ? (int)Math.Ceiling(ShadowBand * 0.35 * scale) : bandPx;
        int leftPx = edge == DockEdge.Right ? 0 : bandPx;
        int rightPx = edge == DockEdge.Left ? 0 : bandPx;

        // 窗口宽度只增不减：放大与呼吸让板一帧宽一帧窄，窗口跟着改尺寸就等于每帧重建分层表面。
        // 板在窗口里居中绘制，多出来的那圈是全透明的，看不出来。图标集合变了才由 ResetPlateWidth 收缩。
        int needWidthPx = platePx.Width + leftPx + rightPx;
        if (needWidthPx > _winWidthPx) _winWidthPx = needWidthPx;
        int winWidthPx = Math.Max(_winWidthPx, needWidthPx);
        int winHeightPx = platePx.Height + upPx + downPx;

        var window = show
            ? new RECT(
                (platePx.Left + platePx.Right) / 2 - winWidthPx / 2, platePx.Top - upPx,
                (platePx.Left + platePx.Right) / 2 - winWidthPx / 2 + winWidthPx, platePx.Top - upPx + winHeightPx)
            : default;

        if (show && !window.Equals(_lastWindow))
        {
            _lastWindow = window;
            SetWindowPos(Handle, IntPtr.Zero, window.Left, window.Top, window.Width, window.Height,
                SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOOWNERZORDER);
        }

        bool unchanged = show
                         && !_hidden          // 上一帧是藏着的：几何可能没变，但内容必须重画
                         && _lastPlate.Equals(platePx)
                         && _lastRadiusPx == radiusPx
                         && Math.Abs(_lastScale - scale) < 1e-9
                         && _lastEdge == edge
                         && _edgesShown == edges;
        if (unchanged) return;

        _lastPlate = platePx;
        _lastRadiusPx = radiusPx;
        _lastScale = scale;
        _lastEdge = edge;
        _edgesShown = edges;

        if (!show)
        {
            if (_hidden) return;
            _hidden = true;
            _tint.Visibility = Visibility.Collapsed;
            _rim.Visibility = Visibility.Collapsed;
            foreach (var layer in _shadows) layer.Visibility = Visibility.Collapsed;
            return;
        }
        _hidden = false;

        // 板在窗口内的位置（DIU）：窗口宽度按最大板宽固定，板居中 —— 放大/呼吸只重画矢量，不动窗口。
        double x = (platePx.Left - window.Left) / scale;
        double y = (platePx.Top - window.Top) / scale;
        double w = platePx.Width / scale;
        double h = platePx.Height / scale;
        double radius = Math.Max(0, radiusPx) / scale;

        _tint.Visibility = Visibility.Visible;
        Canvas.SetLeft(_tint, x);
        Canvas.SetTop(_tint, y);
        _tint.Width = w;
        _tint.Height = h;
        _tint.Clip = radius > 0.5 ? Squircle.Create(new Rect(0, 0, w, h), radius) : null;

        var edgeVisibility = edges ? Visibility.Visible : Visibility.Collapsed;
        _rim.Visibility = edgeVisibility;
        foreach (var layer in _shadows) layer.Visibility = edgeVisibility;
        if (!edges) return;

        // 描边：一整圈**闭合**的 squircle，一条实色线，没有渐变、没有第二道高光。
        _rim.Data = Squircle.Create(
            new Rect(x + RimInset, y + RimInset, Math.Max(0, w - 2 * RimInset), Math.Max(0, h - 2 * RimInset)),
            Math.Max(0, radius - RimInset));

        // 阴影层同样是 squircle：Border 的 CornerRadius 是圆弧，角上会比玻璃板多出一截。
        // 描边中线放在"外扩边界再往里半个带宽"，露出来的阴影正好是 [板边, 板边+band]。
        for (int i = 0; i < _shadows.Length; i++)
        {
            double band = ShadowBands[i];
            double growUp = edge is DockEdge.Bottom or DockEdge.Top ? 0 : band;   // 横向 Dock 才往上扩
            double growDown = edge == DockEdge.Top ? band * 0.35 : band;          // 顶部 Dock：阴影收窄，否则漏到板下面
            double growLeft = edge == DockEdge.Right ? 0 : band;
            double growRight = edge == DockEdge.Left ? 0 : band;
            double grow = Math.Min(Math.Min(growLeft, growRight), Math.Min(growUp, growDown));
            double half = band / 2;
            var layer = _shadows[i];
            layer.StrokeThickness = band;
            layer.Data = Squircle.Create(
                new Rect(x - growLeft + half, y - growUp + half,
                    Math.Max(0, w + growLeft + growRight - band),
                    Math.Max(0, h + growUp + growDown - band)),
                Math.Max(0, radius + grow - half));
        }
    }

    public void ApplyTheme()
    {
        if (Handle == IntPtr.Zero) return;
        bool dark = Theme.IsDark;
        // 真透明：只留一层很淡的 tint，背后是壁纸、窗口还是视频都能透出来（不模糊）。
        // 最大化时也保持这样 —— macOS 的 Zoom 状态下 Dock 那条本来就是壁纸，
        // Dock 只是个悬浮胶囊，不会把整条屏幕底部填实。
        _tint.Background = new SolidColorBrush(dark
            ? Color.FromArgb(0x38, 0x08, 0x08, 0x0C)   // 22%
            : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)); // 25%
        // 描边两种主题都用**白色**：它表达的是"玻璃边缘的反光"，跟主题无关。
        // 早先浅色主题用的是 22% 黑，可浅色 tint 只是一层半透明白 —— 叠在深色壁纸上板子仍然是深灰，
        // 黑描边直接消失（用户截图反馈的"浅色模式不行"）。玻璃越亮，白线就越需要更高的 alpha。
        _rim.Stroke = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x3C : (byte)0x50, 0xFF, 0xFF, 0xFF));
        double shadowAlpha = dark ? 0x4A : 0x18;   // 最内层的不透明度
        for (int i = 0; i < _shadows.Length; i++)
        {
            int alpha = (int)Math.Round(shadowAlpha * ShadowAlphas[i]);
            _shadows[i].Stroke = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 0, 0, 0));
        }
        // 颜色变了要重画一遍描边/阴影（几何没变，_lastPlate 缓存会拦下重排，这里清掉它）
        _lastPlate = new RECT(-1, -1, -1, -1);
    }

    /// <summary>开机时用：把整块玻璃（含阴影）从不透明到淡入（只在 --autostart 首帧调用一次）。</summary>
    public void FadeIn(int ms)
    {
        _root.Opacity = 0;
        _root.BeginAnimation(UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
            });
    }

    /// <summary>
    /// 开机时用：整块玻璃（含阴影）从屏幕底边下方滑上来（fromDiu = 起始下移距离）。
    /// 只动 RenderTransform，不触发布局；日常没有任何动画。
    /// </summary>
    public void SlideIn(int ms, double fromDiu)
    {
        // 挂在 _outer 上：_root 的变换归日常的收起/展开滑动（_slide）所有，两者不能共用一个实例。
        var slide = new TranslateTransform(0, fromDiu);
        _outer.RenderTransform = slide;
        var motion = new System.Windows.Media.Animation.DoubleAnimation(fromDiu, 0, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        motion.Completed += (_, _) =>
        {
            slide.Y = 0;
            slide.BeginAnimation(TranslateTransform.YProperty, null);
        };
        slide.BeginAnimation(TranslateTransform.YProperty, motion);
    }

    public void SetVisible(bool visible)
    {
        if (Handle == IntPtr.Zero || visible == _visible) return;
        _visible = visible;
        ShowWindow(Handle, visible ? SW_SHOWNOACTIVATE : SW_HIDE);
    }

    /// <summary>Kept for the dock's "come back from sleep" path; a layered window has no frame to refresh.</summary>
    public void Reactivate() { }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// The ink over the Dock plate's glass: its five glass layers, 1px rim and soft shadow.
///
/// 玻璃、描边、阴影**必须同一个窗口**：早先描边和阴影画在 Dock 主窗口的 Canvas 上，玻璃是这里的
/// 独立分层窗口，两者靠两次 ShowWindow 分别开关。DWM 合成不看我们的顺序，于是"主窗口已经画了阴影、
/// 玻璃还没出来"或"玻璃已经藏了、阴影还在"的那几帧会露在屏幕上 —— 用户看到的就是一条黑边、
/// 而 Dock 本身没有出现。搬进同一个窗口后，三者只有一次可见性切换，物理上不可能错开。
///
/// 2026-12-19 起玻璃只有一层液态副本（用户定案："只保留这一层，动态的也换成这个"）：<see cref="GlassMaterial"/> 按帧交出一张
/// "玻璃底下那一块"的像素（轻模糊 + 边缘折射，见 <see cref="LiquidGlass"/>；背后在动时跟着重截），
/// 这里把它画在墨水最底下，再把 <see cref="GlassStyle.PaintGlass"/> 的五层着色、描边、阴影画在上面。
/// It is a <b>layered</b> window (per-pixel alpha): a layered window can be clipped to a rounded outline by WPF,
/// so the plate's corners are antialiased (a window region's edges are hard).
///
/// 玻璃的层次（渐变体、顶部高光、底部内阴影、内沿倒角、渐变外沿）统一由 <see cref="GlassStyle.PaintGlass"/>
/// 画在同一个 <see cref="PlateVisual"/> 里，和音乐岛的绘制共用同一份配方；墨水的不透明度按
/// 底座的平均亮度自适应（读数由 <see cref="GlassMaterial"/> 的截屏给出）。
///
/// 窗口矩形 = 玻璃板矩形 **外扩阴影带宽**；板在窗口内的位置由 <see cref="SetPlate"/> 决定。
/// 外扩量随 Dock 贴的屏幕边变化（顶部 Dock 也向上留出带宽：板收起时要从靠近屏幕顶的地方滑出去，窗口不能比板先截断它）。
/// </summary>
internal sealed class BackdropWindow : Window
{
    /// <summary>最外圈阴影带宽（DIU）。窗口按它外扩，阴影才有地方画。</summary>
    const double ShadowBand = GlassStyle.ShadowBand;

    /// <summary>墨水层的自适应档位（底座越亮越厚/越薄），由 <see cref="SetBackdrop"/> 驱动、逐档淡入。</summary>
    readonly TintFader _tint;
    /// <summary>盖在墨水最底下的液态玻璃副本（<see cref="LiquidGlass"/>）；板藏起来时它也停。</summary>
    readonly GlassMaterial _material;

    /// <summary>整块板（玻璃+描边+阴影）在窗口内的平移量。收起/展开只动它 —— 窗口本身尺寸不动。</summary>
    readonly TranslateTransform _slide = new();
    /// <summary>开机滑入动画挂在这一层，和日常的 <see cref="_slide"/> 互不打架。</summary>
    readonly Grid _outer = new();
    readonly PlateVisual _plate = new();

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

        _tint = new TintFader(level => _plate.SetTint(level));
        _material = new GlassMaterial("Dock glass", SetBackdrop, OnMaterialChanged);
        _plate.RenderTransform = _slide;
        _plate.SetTheme(Theme.IsDark);
        _outer.Children.Add(_plate);
        Content = _outer;
    }

    public IntPtr Handle { get; private set; }

    /// <summary>玻璃背后可能有东西在变（窗口切前台/开关/最小化/被拖动）：让液态副本马上开始跟着截。</summary>
    public void RefreshGlass() => GlassMaterial.RefreshAll();

    /// <summary>上次摆的板的静止矩形（物理像素，不含滑动位移）。</summary>
    public RECT PlatePx => _lastPlate;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        MakeToolWindow(Handle);
        DpiChanged += (_, _) => _lastScale = -1;   // 缩放变了，DIU 几何要整段重算
        ApplyTheme();
    }

    /// <summary>
    /// 底座平均色变了（<see cref="BackdropSample"/> 读数，0–255）：换成自适应档位，逐档淡入。
    /// </summary>
    public void SetBackdrop(double r, double g, double b) =>
        _tint.MoveTo(GlassStyle.TintLevel(GlassStyle.BackdropLuma(r, g, b)));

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

        // 窗口要装下阴影：按最外圈带宽外扩，方向取决于 Dock 贴哪条边。顶部也向上留出带宽：
        // 板收起时要从靠近屏幕顶的位置滑出去，窗口上沿如果正好压在板的静止上沿，板会被窗口先截掉一截。
        int bandPx = (int)Math.Ceiling(ShadowBand * scale);
        int upPx = edge == DockEdge.Bottom ? 0 : bandPx;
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

        // 液态玻璃副本跟着板此刻的位置走（滑动中也跟：副本按新位置从同一份原始像素里重画轮廓/折射带）。
        if (show)
        {
            int dx = (int)Math.Round(_slide.X * scale), dy = (int)Math.Round(_slide.Y * scale);
            _material.SetShape(new RECT(platePx.Left + dx, platePx.Top + dy, platePx.Right + dx, platePx.Bottom + dy), radiusPx);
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
            _material.Deactivate();
            _plate.Visibility = Visibility.Collapsed;
            return;
        }
        _hidden = false;

        // 板在窗口内的位置（DIU）：窗口宽度按最大板宽固定，板居中 —— 放大/呼吸只重画矢量，不动窗口。
        double x = (platePx.Left - window.Left) / scale;
        double y = (platePx.Top - window.Top) / scale;
        double w = platePx.Width / scale;
        double h = platePx.Height / scale;
        double radius = Math.Max(0, radiusPx) / scale;

        _plate.Visibility = Visibility.Visible;
        _plate.Place(new Rect(x, y, Math.Max(0, w), Math.Max(0, h)), radius, edge, edges);
        if (_visible) _material.Activate();
    }

    /// <summary>液态玻璃的副本换了/透明度变了：交给墨水层重画。位图的矩形是屏幕像素，换算到板这一层的本地坐标
    /// （板在窗口里摆在静止位置，滑动量由 <see cref="_slide"/> 变换带着走）。</summary>
    void OnMaterialChanged()
    {
        if (_material.Bitmap is not { } bitmap) { _plate.SetMaterial(null, Rect.Empty, 0); return; }
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        var px = _material.BitmapRect;
        var local = new Rect(
            (px.Left - _slide.X * scale - _lastWindow.Left) / scale,
            (px.Top - _slide.Y * scale - _lastWindow.Top) / scale,
            px.Width / scale, px.Height / scale);
        _plate.SetMaterial(bitmap, local, _material.Opacity);
    }

    public void ApplyTheme()
    {
        if (Handle == IntPtr.Zero) return;
        _plate.SetTheme(Theme.IsDark);
        // 颜色变了要重画一遍（几何没变，_lastPlate 缓存会拦下重排，这里清掉它）
        _lastPlate = new RECT(-1, -1, -1, -1);
    }

    /// <summary>开机时用：把整块玻璃（含阴影）从不透明到淡入（只在 --autostart 首帧调用一次）。</summary>
    public void FadeIn(int ms)
    {
        _outer.Opacity = 0;
        _outer.BeginAnimation(UIElement.OpacityProperty,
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
        // 挂在 _outer 上：_plate 的变换归日常的收起/展开滑动（_slide）所有，两者不能共用一个实例。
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
        if (visible) { if (!_hidden) _material.Activate(); }
        else _material.Deactivate();
    }

    /// <summary>Kept for the dock's "come back from sleep" path; a layered window has no frame to refresh.</summary>
    public void Reactivate() { }

    /// <summary>Draws the plate's liquid-glass copy, five glass layers and (optionally) its three shadow bands in one element.</summary>
    sealed class PlateVisual : FrameworkElement
    {
        static readonly double[] ShadowBands = GlassStyle.ShadowBands;

        Rect _plate;
        double _radius;
        DockEdge _edge = DockEdge.Top;
        bool _edges;
        bool _dark = true;
        int _tint;
        // 背后静止后盖在系统模糊上的液态玻璃副本（见 GlassMaterial）；透明度为 0 时什么都不画。
        WriteableBitmap? _material;
        Rect _materialRect;
        double _materialOpacity;
        Pen[] _shadows = [new Pen(Brushes.Black, 1), new Pen(Brushes.Black, 1), new Pen(Brushes.Black, 1)];

        public PlateVisual()
        {
            IsHitTestVisible = false;
            // 副本是按设备像素一比一画的，对齐着落位：别让位图缩放再把它重采样一遍。
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        public void SetMaterial(WriteableBitmap? bitmap, Rect rect, double opacity)
        {
            _material = bitmap;
            _materialRect = rect;
            _materialOpacity = opacity;
            InvalidateVisual();
        }

        public void SetTheme(bool dark)
        {
            _dark = dark;
            var shadows = new Pen[3];
            for (int i = 0; i < 3; i++)
            {
                var brush = new SolidColorBrush(GlassStyle.Shadow(dark, i));
                brush.Freeze();
                var pen = new Pen(brush, ShadowBands[i]) { LineJoin = PenLineJoin.Round };
                pen.Freeze();
                shadows[i] = pen;
            }
            _shadows = shadows;
            InvalidateVisual();
        }

        public void SetTint(int tint)
        {
            if (tint == _tint) return;
            _tint = tint;
            InvalidateVisual();
        }

        public void Place(Rect plate, double radius, DockEdge edge, bool edges)
        {
            if (_plate == plate && Math.Abs(_radius - radius) < 0.001 && _edge == edge && _edges == edges) return;
            _plate = plate;
            _radius = radius;
            _edge = edge;
            _edges = edges;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_plate.Width <= 0 || _plate.Height <= 0) return;

            if (_edges)
            {
                for (int i = 0; i < 3; i++)
                {
                    double band = ShadowBands[i];
                    double growUp = _edge is DockEdge.Bottom or DockEdge.Top ? 0 : band;
                    double growDown = _edge == DockEdge.Top ? band * 0.35 : band;
                    double growLeft = _edge == DockEdge.Right ? 0 : band;
                    double growRight = _edge == DockEdge.Left ? 0 : band;
                    double grow = Math.Min(Math.Min(growLeft, growRight), Math.Min(growUp, growDown));
                    double half = band / 2;
                    var layer = new Rect(
                        _plate.X - growLeft + half, _plate.Y - growUp + half,
                        Math.Max(0, _plate.Width + growLeft + growRight - band),
                        Math.Max(0, _plate.Height + growUp + growDown - band));
                    dc.DrawGeometry(null, _shadows[i], Squircle.Create(layer, Math.Max(0, _radius + grow - half)));
                }
            }

            if (_material is { } material && _materialOpacity > 0 && _materialRect.Width > 0 && _materialRect.Height > 0)
            {
                // 轮廓用同一条 squircle：副本自己的轮廓是圆弧，只在角部差亚像素，裁掉就严丝合缝。
                dc.PushClip(Squircle.Create(_plate, _radius));
                dc.PushOpacity(_materialOpacity);
                dc.DrawImage(material, _materialRect);
                dc.Pop();
                dc.Pop();
            }

            GlassStyle.PaintGlass(dc, _plate, _radius, _dark, island: false, rim: _edges, tint: _tint);
        }
    }
}

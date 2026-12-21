using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;
using ShapeRectangle = System.Windows.Shapes.Rectangle;

namespace MacDock.UI;

/// <summary>
/// Generic now-playing pill. One layered WPF window draws BOTH the glass (same GlassStyle as the
/// Dock's BackdropWindow: tint, continuous-corner squircle, rim, three shadow bands) and the content.
/// Keeping them in one render tree avoids two topmost layered windows drifting apart by a frame.
///
/// 玻璃底下不再有单独的模糊底座了（2026-12-19 用户定案：只保留液态玻璃这一层，动态也用它）：
/// <see cref="GlassMaterial"/> 按帧交出胶囊底下那一块的轻模糊 + 边缘折射副本，<see cref="GlassPlateVisual"/> 把它画在墨水底下。
/// 胶囊滑动/展开/让位只改本窗口的几何（窗口位置 + 胶囊局部矩形），副本每次按新矩形重画，永远和内容同一个窗口同一帧。
///
/// Motion is a physical, interruptible spring on width/height/radius (same approach as Apple fluid
/// interfaces): hovering away mid-expand keeps velocity and settles back without a seam. Content views
/// have fixed size and are revealed by a squircle Clip while opacity crosses over from compact to
/// expanded — no Width/Height layout animation and no per-frame rebuild of a second window.
/// </summary>
internal sealed class MusicIslandWindow : Window
{
    const double StageWidth = 460, StageHeight = 250, TopMargin = 7;
    const double CompactWidth = 236, CompactHeight = 36, CompactRadius = CompactHeight / 2;
    const double ExpandedWidth = 388, ExpandedRadius = 30;
    // 封面永远按展开后最大边长 56 布局，展开/收起/小圆退场只改 ScaleTransform 与 Clip 比例，
    // 不再每帧改 Width/Height（逐帧改尺寸会让 WPF 布局取整和图片重采样把封面抖成 1px 台阶；
    // Dock 图标早就改成固定边长 + ScaleTransform 了，见 DockItemView.SetIconBase）。
    const double CoverBaseSize = 56;
    // Vertical yielding: while the primary top Dock is revealed, the island stays horizontally
    // centred and slides directly below the Dock plate (never sideways to a Dock end).
    public const double CompactPillHeight = CompactHeight;
    public const double YieldGapDiu = 5.4;   // tightened 40% from 9 DIU
    // 展开停留保护：原 300ms 加 0.15s = 450ms，指针离开展开卡片后保持展开再自动收起（用户 2026-12-20 指定）。
    const int HoverCollapseMs = 450;
    // 2026-12-19 用户：“把灵动岛触发方式都改成点击，收起自动，和在无窗口桌面的时候对齐。”
    // 所有情形统一成桌面常驻 Dock 下的规则：**只有点击胶囊才展开**（悬停/停留多久都不展开），
    // 展开后指针离开胶囊或卡片满 HoverCollapseMs 自动收起（_hoverOut / _pointerWatch）。
    // 2026-12-20 补充：滑出/收回/让位运动途中点击完全忽略，只有稳定停在最终位置（CanClickCapsule）才接受点击；
    // 所在屏有最大化/压在岛上的贴靠窗口时随顶部 Dock 显隐，覆盖解除后从顶部滑回常驻位。
    static readonly TimeSpan PauseLinger = TimeSpan.FromMinutes(2);
    static readonly Color DefaultAccentDark = Color.FromRgb(0xE8, 0xC8, 0x7C);
    static readonly Color DefaultAccentLight = Color.FromRgb(0x9A, 0x6B, 0x16);
    const string PlayGlyph = "\uE768", PauseGlyph = "\uE769", PreviousGlyph = "\uE892", NextGlyph = "\uE893";

    readonly SmtcMediaService _media;
    readonly MediaTimelineHold _timelineHold = new();
    // 截取区域比胶囊每边多留的宽度（物理像素）：盖住展开（宽 +114px、向下 +72px）和让位下移的余量，中间不用换区域重截。
    const int GlassMarginPx = 136;
    /// <summary>墨水层的自适应档位（底座越亮越厚/越薄），由 <see cref="GlassMaterial"/> 驱动、逐档淡入。</summary>
    readonly TintFader _tint;
    /// <summary>胶囊底下那一块轻模糊 + 边缘折射的液态副本（唯一的玻璃层）；胶囊收出屏幕时停。</summary>
    readonly GlassMaterial _material;
    double _currentRadius = CompactRadius;
    // 窗口左上角在屏幕上的物理像素（UpdatePlacement 记下）：胶囊的 DIP 几何换算成屏幕像素要用。
    int _windowLeft, _windowTop;
    bool _windowPlaced;

    // Fixed geometry stage; only the plate rectangle/radius changes during a spring animation.
    readonly Canvas _stage;
    readonly GlassPlateVisual _glass;
    readonly ShapeRectangle _hitArea;
    readonly Canvas _contentLayer;
    readonly TranslateTransform _contentShift = new();
    readonly ScaleTransform _expandedScale = new(1, 1);

    readonly Grid _compactView;
    readonly TextBlock _compactTitle;
    // Shared elements (SwiftUI matchedGeometryEffect equivalent): one album cover and one equalizer
    // physically travel/interpolate between compact and expanded geometry instead of cross-fading copies.
    readonly Border _morphCoverFrame;
    readonly Image _morphCover;
    readonly TextBlock _morphPlaceholder;
    readonly ScaleTransform _morphCoverScale = new(1, 1);
    double _coverClipRatio = 0.225;
    BitmapScalingMode _coverScaling = BitmapScalingMode.HighQuality;
    readonly EqualizerVisual _morphBars;
    readonly ScaleTransform _morphBarsScale = new(1, 1);
    readonly MinimalRingVisual _minimalRing;

    readonly Grid _expandedView;
    readonly StackPanel _textStack;
    readonly TextBlock _titleText, _artistText;
    readonly Grid _progressRow, _progressHit;
    readonly SquircleSurface _progressTrack, _progressFill;
    readonly TextBlock _elapsedText, _totalText;
    readonly StackPanel _controls;
    readonly IslandButton _previousButton, _playButton, _nextButton;

    readonly DispatcherTimer _hoverOut, _linger, _layoutDeadline, _progressTick, _pointerWatch;

    // Three springs share response/damping so the pill, radius and height move as one body.
    readonly Spring _width = new(CompactWidth, 0.08);
    readonly Spring _height = new(CompactHeight, 0.05);
    readonly Spring _radius = new(CompactRadius, 0.02);
    // Same critically damped response as the Dock retract / island close; used only for leaving the screen.
    readonly Spring _exitSpring = new(0, 0.0015);
    // 覆盖模式的 Minimal 退场：跟随让位 → 胶囊收成带封面/播放进度环的小圆 → 越来越小到顶隐藏。
    readonly Spring _minimalSinkSpring = new(0, 0.0015);
    enum MinimalPhase { None, Follow, Morph, Shrink }
    MinimalPhase _minimalPhase;
    double _minimalElapsed;
    // 展开卡片/收起弹簧还没结束时被要求 Minimal：等它按原来的展开→胶囊弹簧收完，再启动 Minimal，
    // 不能直接 Snap 把卡片瞬间拍成胶囊（用户 2026-12-20：“从展开到胶囊太快了，原本就很好”）。
    bool _minimalPending;
    bool _minimalReturning;
    double _minimalSink;
    long _minimalStartedAt;
    bool MinimalActive => _minimalPhase != MinimalPhase.None;
    TimeSpan _lastFrame;
    bool _animating;
    bool _exiting;
    long _exitStartedAt;
    double _expandedTargetHeight = 84;
    // Dock drives this directly from its own _hide spring: 0 = at top, 1 = yielded below the Dock.
    double _dockAmount;
    double _dockYieldCenterYPx;
    long _cursorOutsideSince;
    // Desktop with no app windows: Dock is pinned open. Let the island expand below it and keep Dock visible.
    // When a real window appears this goes false: Dock retracts and the island resets upward to compact at home.
    bool _expandBelowDock;
    // 岛所在屏有最大化/压在岛上的贴靠窗口：随顶部自动隐藏 Dock 显隐（见 IslandScreenState）。
    bool _screenCovered;
    // 任务栏在顶部时（A1）：岛贴在 Dock 内侧，随 Dock 移动/显隐；expandUp = Dock 在底部、卡片向上展开。
    bool _embedded;
    bool _embeddedExpandUp;
    int _embeddedCenterYPx;
    bool _standaloneBottom;   // 设置强制屏幕底部：独立灵动岛贴屏幕底部居中、向上展开
    // 上次是因为覆盖才收起的：覆盖解除后从顶部滑出来，而不是在常驻位瞬间出现。
    bool _hiddenByCovered;
    // 点击必须按下和抬起都落在胶囊上（挡住“在别处按下、抬起时岛滑到光标下”的误触）。
    bool _pressedOnPill;
    bool _topmost = true;

    IntPtr _hwnd;
    MediaTrack? _track;
    BitmapSource? _art;
    bool _allowShow, _shown, _expanded;
    DateTimeOffset? _pausedSince;
    Display _display;
    double _topOffsetDiu;
    string _placementKey = "";
    Rect _currentPlate;
    Color _accentColor = DefaultAccentDark;
    Brush _accentBrush = Frozen(DefaultAccentDark);
    Brush _primaryBrush = Frozen(Color.FromRgb(0xF7, 0xF7, 0xF9));
    Brush _secondaryBrush = Frozen(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF));
    Brush _faintBrush = Frozen(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
    Brush _coverBackdrop = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    Brush _trackBrush = Frozen(Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF));
    Brush _hoverBrush = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    bool _seeking;
    double _seekFraction, _seekPreviewFraction;
    DateTimeOffset _seekPreviewUntil;

    public MusicIslandWindow(SmtcMediaService media)
    {
        _media = media;
        Title = "MacDock Music Island";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = StageWidth;
        Height = StageHeight;
        Left = -32000;
        Top = -32000;
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        _glass = new GlassPlateVisual { Width = StageWidth, Height = StageHeight, IsHitTestVisible = false };
        _tint = new TintFader(level => _glass.SetTint(level));
        _material = new GlassMaterial("Island glass",
            (r, g, b) => _tint.MoveTo(GlassStyle.TintLevel(GlassStyle.BackdropLuma(r, g, b))), OnMaterialChanged, GlassMarginPx);
        _hitArea = new ShapeRectangle { Fill = Frozen(Color.FromArgb(2, 0, 0, 0)) };
        _contentLayer = new Canvas { Width = StageWidth, Height = StageHeight, RenderTransform = _contentShift };
        _stage = new Canvas { Width = StageWidth, Height = StageHeight, ClipToBounds = false };
        _minimalRing = new MinimalRingVisual { Width = StageWidth, Height = StageHeight, IsHitTestVisible = false };
        _stage.Children.Add(_glass);
        _stage.Children.Add(_hitArea);
        _stage.Children.Add(_contentLayer);
        _stage.Children.Add(_minimalRing);

        // Compact content: fixed size, centred in the stage. During expansion it stays put and fades out.
        // Its cover/bars are invisible layout spacers; the shared morph visuals occupy the same coordinates.
        _compactTitle = new TextBlock
        {
            FontFamily = Typo.Ui, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0),
        };
        var compactBarsSpace = new Border { Width = 21.6, Height = 16, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var compactCoverSpace = new Border { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _compactView = new Grid
        {
            Width = CompactWidth, Height = CompactHeight, Margin = new Thickness(0),
            Background = Brushes.Transparent,
        };
        var compactInset = new Grid { Margin = new Thickness(7, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
        compactInset.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compactInset.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        compactInset.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        compactInset.Children.Add(compactCoverSpace);
        Grid.SetColumn(_compactTitle, 1); compactInset.Children.Add(_compactTitle);
        Grid.SetColumn(compactBarsSpace, 2); compactInset.Children.Add(compactBarsSpace);
        _compactView.Children.Add(compactInset);
        Canvas.SetLeft(_compactView, (StageWidth - CompactWidth) / 2);
        Canvas.SetTop(_compactView, TopMargin);
        _contentLayer.Children.Add(_compactView);

        // Expanded content: fixed width, height changes only when capability rows change (not each frame).
        _expandedView = new Grid
        {
            // Canvas gives children unlimited space, so Width/Height must exclude this margin (unlike Grid stretch).
            Width = ExpandedWidth - 32, Height = _expandedTargetHeight - 20, Margin = new Thickness(16, 10, 16, 10),
            RenderTransform = _expandedScale, RenderTransformOrigin = new Point(0.5, 0),
            Visibility = Visibility.Collapsed, Opacity = 0, IsHitTestVisible = false,
        };
        _expandedView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _expandedView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _expandedView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var expandedCoverSpace = new Border { Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var expandedBarsSpace = new Border { Width = 27, Height = 20, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _titleText = new TextBlock
        {
            FontFamily = Typo.Ui, FontSize = 15, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        };
        _artistText = new TextBlock
        {
            FontFamily = Typo.Ui, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        };
        _textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        _textStack.Children.Add(_titleText);
        _textStack.Children.Add(_artistText);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(expandedCoverSpace);
        Grid.SetColumn(_textStack, 1); top.Children.Add(_textStack);
        Grid.SetColumn(expandedBarsSpace, 2); top.Children.Add(expandedBarsSpace);
        _expandedView.Children.Add(top);

        _progressFill = new SquircleSurface
        {
            Height = 4, Radius = 2, Background = _accentBrush,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0,
        };
        _progressTrack = new SquircleSurface
        {
            Height = 4, Radius = 2,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            Child = _progressFill, Cursor = Cursors.Arrow,
        };
        _progressHit = new Grid { Height = 18, Background = Brushes.Transparent };
        _progressHit.Children.Add(_progressTrack);
        _elapsedText = TimeLabel(HorizontalAlignment.Left);
        _totalText = TimeLabel(HorizontalAlignment.Right);
        var times = new Grid();
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        times.Children.Add(_elapsedText);
        Grid.SetColumn(_totalText, 1); times.Children.Add(_totalText);
        var progressStack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        progressStack.Children.Add(_progressHit);
        progressStack.Children.Add(times);
        _progressRow = new Grid { Visibility = Visibility.Collapsed, Children = { progressStack } };
        Grid.SetRow(_progressRow, 1); _expandedView.Children.Add(_progressRow);

        _previousButton = new IslandButton(PreviousGlyph, 18, 34, () => _ = _media.PreviousAsync());
        _playButton = new IslandButton(PlayGlyph, 20, 34, () => _ = _media.TogglePlayPauseAsync());
        _nextButton = new IslandButton(NextGlyph, 18, 34, () => _ = _media.NextAsync());
        _controls = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0),
            Children = { _previousButton, _playButton, _nextButton }, Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_controls, 2); _expandedView.Children.Add(_controls);
        Canvas.SetLeft(_expandedView, (StageWidth - ExpandedWidth) / 2);
        Canvas.SetTop(_expandedView, TopMargin);
        _contentLayer.Children.Add(_expandedView);

        // Shared album art and equalizer always sit above the clipped text views. One instance each.
        _morphCoverFrame = BuildCoverFrame(CoverBaseSize, out _morphCover, out _morphPlaceholder);
        _morphCoverFrame.IsHitTestVisible = false;
        _morphCoverFrame.RenderTransformOrigin = new Point(0, 0);
        _morphCoverFrame.RenderTransform = _morphCoverScale;
        // 位置也允许亚像素：否则 1px 的布局取整会在展开时和缩放抖动叠在一起。
        _morphCoverFrame.UseLayoutRounding = false;
        _morphCoverFrame.SnapsToDevicePixels = false;
        Canvas.SetLeft(_morphCoverFrame, 119); Canvas.SetTop(_morphCoverFrame, 12);
        _stage.Children.Add(_morphCoverFrame);
        _morphBars = new EqualizerVisual(height: 16, barWidth: 2.4, gap: 2.0)
        {
            RenderTransformOrigin = new Point(0, 0), RenderTransform = _morphBarsScale, IsHitTestVisible = false,
        };
        Canvas.SetLeft(_morphBars, 316.4); Canvas.SetTop(_morphBars, 17);
        _stage.Children.Add(_morphBars);

        Content = _stage;

        _hoverOut = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(HoverCollapseMs) };
        _hoverOut.Tick += (_, _) => { _hoverOut.Stop(); if (_shown && _expanded && !_seeking && !CursorOverPill(12)) SetExpanded(false, animate: true); };
        // WPF MouseLeave is unreliable while a layered window is moving or its siblings change visibility.
        // A light OS-cursor watchdog makes auto-collapse deterministic: 展开后指针离开胶囊（或展开卡片）满
        // HoverCollapseMs 就自动收起（和桌面常驻 Dock 下的行为一致）。展开只由点击触发，悬停不再展开。
        _pointerWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
        _pointerWatch.Tick += (_, _) =>
        {
            // 每拍都通知 Dock 复核“指针是否在岛上”，包括退场途中（分层窗口移动时 WPF MouseMove 不可靠）。
            PointerActivity?.Invoke();
            if (!_shown || _exiting) { _cursorOutsideSince = 0; return; }
            bool over = CursorOverPill(12);
            long now = Environment.TickCount64;
            if (!_expanded) { _cursorOutsideSince = 0; return; }
            if (over || _seeking) { _cursorOutsideSince = 0; return; }
            if (_cursorOutsideSince == 0) { _cursorOutsideSince = now; return; }
            if (now - _cursorOutsideSince >= HoverCollapseMs)
            {
                _cursorOutsideSince = 0;
                _hoverOut.Stop();
                SetExpanded(false, animate: true);
            }
        };
        _linger = new DispatcherTimer(DispatcherPriority.Background);
        _linger.Tick += (_, _) => { _linger.Stop(); RefreshVisibility(DateTimeOffset.UtcNow); };
        _layoutDeadline = new DispatcherTimer(DispatcherPriority.Background);
        _layoutDeadline.Tick += (_, _) =>
        {
            _layoutDeadline.Stop();
            var now = DateTimeOffset.UtcNow;
            if (_shown) { UpdateTargetLayout(now); UpdateProgress(now); }
        };
        _progressTick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _progressTick.Tick += (_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            if (_shown) UpdateProgress(now);
            UpdateProgressTimer(now);
        };
        _stage.MouseEnter += OnStageEnter;
        _stage.MouseLeave += OnStageLeave;
        _stage.MouseMove += (_, _) => PointerActivity?.Invoke();
        _stage.PreviewMouseLeftButtonDown += (_, _) =>
        {
            // 只在岛已经稳定停在当前位置、且按下就落在胶囊上时才记住这次按下；
            // 滑出/收回/让位运动途中点击完全忽略，不排队、不记 pending。
            _pressedOnPill = CanClickCapsule() && CursorOverPill(12);
        };
        _stage.MouseLeftButtonUp += (_, e) =>
        {
            bool pressed = _pressedOnPill;
            _pressedOnPill = false;
            if (!pressed) return;
            if (!CanClickCapsule() || !CursorOverPill(12)) return;
            SetExpanded(true, animate: true);
            e.Handled = true;
        };
        _progressHit.MouseLeftButtonDown += OnProgressDown;
        _progressHit.MouseMove += OnProgressMove;
        _progressHit.MouseLeftButtonUp += OnProgressUp;
        _progressHit.LostMouseCapture += (_, _) => { if (_seeking) { _seeking = false; UpdateProgress(DateTimeOffset.UtcNow); } };
        _progressTrack.SizeChanged += (_, _) => { if (_shown) UpdateProgress(DateTimeOffset.UtcNow); };
        Closed += (_, _) => { StopTimers(); StopAnimating(); _material.Deactivate(); };
        ApplyTheme();
        ApplyFrame();
    }

    /// <summary>液态副本跟着胶囊走：每帧把胶囊此刻的屏幕矩形交给它重画（胶囊滑动/展开/让位都只改这个矩形）。</summary>
    void UpdateGlass()
    {
        if (!_shown || _display.Scale <= 0 || !_windowPlaced) return;
        _material.SetShape(PlatePx(), (int)Math.Round(_currentRadius * _display.Scale));
        _material.Activate();
    }

    /// <summary>胶囊此刻在屏幕上的矩形（物理像素），按 WPF 自己的 DIP → 像素映射算：液态副本要和墨水逐像素对齐。</summary>
    RECT PlatePx()
    {
        double scale = _display.Scale > 0 ? _display.Scale : 1;
        return new RECT(
            _windowLeft + (int)Math.Round(_currentPlate.Left * scale), _windowTop + (int)Math.Round(_currentPlate.Top * scale),
            _windowLeft + (int)Math.Round(_currentPlate.Right * scale), _windowTop + (int)Math.Round(_currentPlate.Bottom * scale));
    }

    /// <summary>液态玻璃的副本换了/透明度变了：交给墨水层重画。位图的矩形是屏幕像素，换算到窗口里的 DIU。</summary>
    void OnMaterialChanged()
    {
        if (_material.Bitmap is not { } bitmap) { _glass.SetMaterial(null, Rect.Empty, 0); return; }
        double scale = _display.Scale > 0 ? _display.Scale : 1;
        var px = _material.BitmapRect;
        _glass.SetMaterial(bitmap, new Rect((px.Left - _windowLeft) / scale, (px.Top - _windowTop) / scale, px.Width / scale, px.Height / scale),
            _material.Opacity);
    }

    /// <summary>有窗口切到前台 / 开关 / 最小化 / 被拖动：岛在屏幕上时让液态副本马上开始跟着截。</summary>
    void OnBackdropChanged()
    {
        if (_shown) GlassMaterial.RefreshAll();
    }

    void OnBackdropMoved() => OnBackdropChanged();

    static Brush Frozen(Color color) { var b = new SolidColorBrush(color); b.Freeze(); return b; }

    static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    static TextBlock TimeLabel(HorizontalAlignment align) => new()
    {
        FontFamily = Typo.Ui, FontSize = 10.5, HorizontalAlignment = align, Text = "",
    };

    /// <summary>封面动画缩放时用线性采样（HighQuality=Fant 在逐帧缩放时既慢又会闪），停下再切回高质量。</summary>
    void SetCoverScaling(bool animated)
    {
        var mode = animated ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality;
        if (mode == _coverScaling) return;
        _coverScaling = mode;
        RenderOptions.SetBitmapScalingMode(_morphCover, mode);
    }

    void SetCoverClipRatio(double ratio)
    {
        ratio = Math.Clamp(ratio, 0.0, 0.5);
        if (Math.Abs(ratio - _coverClipRatio) < 0.0005) return;
        _coverClipRatio = ratio;
        _morphCoverFrame.Clip = Squircle.Create(new Rect(0, 0, CoverBaseSize, CoverBaseSize), CoverBaseSize * ratio);
    }

    static Border BuildCoverFrame(double size, out Image image, out TextBlock placeholder)
    {
        image = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        placeholder = new TextBlock
        {
            Text = "\uE8D6", FontFamily = Typo.Icons, FontSize = Math.Round(size * 0.42),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var stack = new Grid();
        stack.Children.Add(placeholder);
        stack.Children.Add(image);
        // Dock icons use the continuous 0.225×side squircle (IconArt.CornerRatio); cover art is an icon too.
        // Border.CornerRadius does not clip its child Image, so a geometric Clip is mandatory.
        return new Border
        {
            Width = size, Height = size, Background = Brushes.Transparent,
            Clip = Squircle.Create(new Rect(0, 0, size, size), size * 0.225),
            ClipToBounds = true, Child = stack, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>Re-reads the system theme; the glass palette comes from the same GlassStyle as the Dock.</summary>
    public void ApplyTheme()
    {
        bool dark = Theme.IsDark;
        _primaryBrush = Frozen(dark ? Color.FromRgb(0xF9, 0xF9, 0xFB) : Color.FromRgb(0x10, 0x11, 0x14));
        _secondaryBrush = Frozen(dark ? Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD8, 0x1D, 0x1D, 0x22));
        _faintBrush = Frozen(dark ? Color.FromArgb(0xBC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xBA, 0x1D, 0x1D, 0x22));
        _coverBackdrop = Frozen(dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0, 0, 0));
        _trackBrush = Frozen(dark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0, 0, 0));
        _hoverBrush = Frozen(dark ? Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0, 0, 0));
        _compactTitle.Foreground = _primaryBrush;
        _titleText.Foreground = _primaryBrush;
        _artistText.Foreground = _secondaryBrush;
        _elapsedText.Foreground = _faintBrush;
        _totalText.Foreground = _faintBrush;
        _morphPlaceholder.Foreground = _faintBrush;
        _morphCoverFrame.Background = _coverBackdrop;
        _progressTrack.Background = _trackBrush;
        _previousButton.SetTheme(_primaryBrush, _hoverBrush);
        _playButton.SetTheme(_primaryBrush, _hoverBrush);
        _nextButton.SetTheme(_primaryBrush, _hoverBrush);
        UpdateAccent(dark);
        _glass.SetTheme(dark);
    }

    void UpdateAccent(bool dark)
    {
        _accentColor = ArtworkAccent(_art, dark);
        _accentBrush = Frozen(_accentColor);
        _morphBars.SetColor(_accentColor);
        _progressFill.Background = _accentBrush;
        _minimalRing.SetAccent(_accentColor);
    }

    void OnStageEnter(object sender, MouseEventArgs e)
    {
        // 悬停只负责"别收起"：指针在展开卡片上时取消待收起的计时；展开本身只认点击。
        _hoverOut.Stop();
        PointerActivity?.Invoke();
    }

    void OnStageLeave(object sender, MouseEventArgs e)
    {
        _pressedOnPill = false;
        PointerActivity?.Invoke();
        if (_shown && _expanded && !_seeking) _hoverOut.Start();
    }

    /// <summary>指针在岛窗口上的即时通知（鼠标进入/移动/离开）：Dock 据此立刻校验是否要保持展开。</summary>
    public Action? PointerActivity { get; set; }

    /// <summary>当前是否接受点击展开：只在岛稳定停在当前位置时（滑出/收回/让位运动途中一律忽略）。</summary>
    bool CanClickCapsule() => IslandVisibility.CanClickCapsule(
        shown: _shown,
        exiting: _exiting || MinimalActive || _minimalReturning,
        expanded: _expanded,
        exitSettled: _exitSpring.Target == 0 && _exitSpring.IsSettled,
        shapeSettled: _width.IsSettled && _height.IsSettled && _radius.IsSettled && Math.Abs(_minimalSink) < 0.001,
        screenCovered: _screenCovered,
        dockReveal: _dockAmount);

    void SetExpanded(bool expanded, bool animate)
    {
        if (expanded && (!CanClickCapsule() || _exiting || MinimalActive || _minimalReturning)) return;
        if (_expanded == expanded) return;
        _expanded = expanded;
        if (!expanded && _seeking)
        {
            _seeking = false;
            _progressHit.ReleaseMouseCapture();
        }
        var now = DateTimeOffset.UtcNow;
        UpdateTargetLayout(now);
        // Apple-style spring parameters, matching Boring Notch's SwiftUI island:
        // open  .spring(response: 0.42, dampingFraction: 0.8)  (tiny organic overshoot)
        // close .spring(response: 0.45, dampingFraction: 1.0)  (critically damped, no bounce)
        double response = expanded ? 0.42 : 0.45;
        double damping = expanded ? 0.80 : 1.0;
        _width.Target = expanded ? ExpandedWidth : CompactWidth;
        _width.Response = response; _width.DampingRatio = damping;
        _height.Target = expanded ? _expandedTargetHeight : CompactHeight;
        _height.Response = response; _height.DampingRatio = damping;
        _radius.Target = expanded ? ExpandedRadius : CompactRadius;
        _radius.Response = response; _radius.DampingRatio = damping;
        if (!animate)
        {
            _width.Snap(_width.Target); _height.Snap(_height.Target); _radius.Snap(_radius.Target);
            StopAnimating();
            ApplyFrame();
        }
        else StartAnimating();
        UpdateProgressTimer(now);
    }

    void StartAnimating()
    {
        if (_animating) return;
        _animating = true;
        _lastFrame = default;
        CompositionTarget.Rendering += OnFrame;
    }

    void StopAnimating()
    {
        if (!_animating) return;
        CompositionTarget.Rendering -= OnFrame;
        _animating = false;
        _lastFrame = default;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;   // Rendering can fire more than once in a frame
        double dt = _lastFrame == default ? 1.0 / 60 : Math.Min((now - _lastFrame).TotalSeconds, 1.0 / 30);
        if (dt <= 0) return;
        _lastFrame = now;
        _width.Step(dt); _height.Step(dt); _radius.Step(dt); _exitSpring.Step(dt);
        if (MinimalActive)
        {
            _minimalElapsed += dt;
            if (_minimalElapsed >= IslandMinimal.TotalSeconds) { FinishMinimalExit(); return; }
            _minimalPhase = _minimalElapsed < IslandMinimal.FollowSeconds ? MinimalPhase.Follow
                : _minimalElapsed < IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds ? MinimalPhase.Morph
                : MinimalPhase.Shrink;
        }
        if (_minimalReturning)
        {
            _minimalSinkSpring.Step(dt);
            _minimalSink = Math.Clamp(_minimalSinkSpring.Value, 0, 1);
            if (_minimalSinkSpring.IsSettled && _width.IsSettled && _height.IsSettled && _radius.IsSettled)
            {
                _minimalReturning = false;
                _minimalSink = 0;
                _minimalSinkSpring.Snap(0);
            }
        }
        ApplyFrame();
        if (MinimalActive || _minimalReturning) return;
        if (_width.IsSettled && _height.IsSettled && _radius.IsSettled && _exitSpring.IsSettled)
        {
            _width.Snap(_width.Target); _height.Snap(_height.Target); _radius.Snap(_radius.Target);
            _exitSpring.Snap(_exitSpring.Target);
            bool finishedExit = _exiting && _exitSpring.Target == 1;
            if (_minimalPending)
            {
                _minimalPending = false;
                var at = DateTimeOffset.UtcNow;
                bool hasTrack = _track is { Title.Length: > 0 };
                bool linger = _pausedSince is { } paused && at - paused < PauseLinger;
                bool media = hasTrack && (_track!.State == MediaPlaybackState.Playing || linger);
                bool show = IslandVisibility.IsVisible(_allowShow, media, _screenCovered, _dockAmount);
                if (!show && _screenCovered && _shown && !_exiting)
                {
                    StartMinimalExit(skipFollow: true);
                    ApplyFrame();
                    return;
                }
            }
            StopAnimating();
            if (finishedExit) { FinishExit(); return; }
            ApplyFrame();
        }
    }

    /// <summary>
    /// 覆盖模式下 Dock 开始收回：0.15s 跟随让位 → 0.25s 收成带封面/播放进度环的小圆 →
    /// 0.35s 按 iOS 返回桌面式加速退出曲线越缩越小、到顶隐藏（合计 0.75s）。
    /// </summary>
    void StartMinimalExit(bool skipFollow = false)
    {
        if (MinimalActive || _minimalReturning || _exiting || !_shown || _minimalPending) return;
        // 展开卡片或收起弹簧还在路上：先保持原来的展开→胶囊弹簧走完（0.45s），
        // 收成胶囊后再开始 Minimal，别在中途 Snap 宽度让卡片瞬移成胶囊。
        bool compactSettled = _width.IsSettled && _height.IsSettled && _radius.IsSettled
            && Math.Abs(_width.Value - CompactWidth) < 0.05
            && Math.Abs(_height.Value - CompactHeight) < 0.05;
        if (!compactSettled)
        {
            _minimalPending = true;
            if (_expanded) SetExpanded(false, animate: true);
            else
            {
                _width.Target = CompactWidth; _height.Target = CompactHeight; _radius.Target = CompactRadius;
                _width.Response = 0.45; _height.Response = 0.45; _radius.Response = 0.45;
                _width.DampingRatio = 1.0; _height.DampingRatio = 1.0; _radius.DampingRatio = 1.0;
                StartAnimating();
            }
            return;
        }
        _minimalStartedAt = Environment.TickCount64;
        _minimalElapsed = skipFollow ? IslandMinimal.FollowSeconds : 0;
        _minimalPhase = skipFollow ? MinimalPhase.Morph : MinimalPhase.Follow;
        _minimalReturning = false;
        _minimalSink = 0;
        _minimalSinkSpring.Snap(0);
        _hoverOut.Stop();
        _pressedOnPill = false;
        if (_seeking) { _seeking = false; _progressHit.ReleaseMouseCapture(); }
        _minimalPending = false;
        if (_expanded) SetExpanded(false, animate: false);
        _width.Snap(CompactWidth); _height.Snap(CompactHeight); _radius.Snap(CompactRadius);
        _exitSpring.Snap(0);
        _progressTick.Stop();
        Log.Info(skipFollow
            ? "MusicIsland: minimal exit start after card collapse (0.25 morph + 0.35 shrink)"
            : "MusicIsland: minimal exit start (0.15 follow + 0.25 morph + 0.35 shrink)");
        StartAnimating();
    }

    /// <summary>Dock 又露出来了（或指针压住岛让 Dock 反悔）：从当前几何可打断地长回胶囊。</summary>
    void CancelMinimalExit()
    {
        if (!MinimalActive) return;
        double elapsed = _minimalElapsed;
        double width = CompactWidth, height = CompactHeight, radius = CompactRadius, sink = 0;
        if (elapsed >= IslandMinimal.FollowSeconds)
        {
            if (elapsed < IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds)
            {
                double p = Smooth(IslandMinimal.PhaseProgress(elapsed, IslandMinimal.FollowSeconds, IslandMinimal.MorphSeconds));
                width = CompactWidth + (IslandMinimal.CircleDiameterDiu - CompactWidth) * p;
                height = CompactHeight;
                radius = CompactHeight / 2;
            }
            else
            {
                double q = IslandMinimal.PhaseProgress(elapsed,
                    IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds, IslandMinimal.ShrinkSeconds);
                double e = IslandMinimal.IosHomeExitCurve(q);
                double remain = 1 - e;
                width = height = IslandMinimal.CircleDiameterDiu * remain;
                radius = IslandMinimal.CircleDiameterDiu / 2 * remain;
                sink = e;
            }
        }
        _minimalPhase = MinimalPhase.None;
        _minimalElapsed = 0;
        Log.Info($"MusicIsland: minimal exit reversed after {Environment.TickCount64 - _minimalStartedAt}ms");
        if (elapsed < IslandMinimal.FollowSeconds + 0.001)
        {
            _minimalReturning = false;
            _minimalSink = 0;
            _minimalSinkSpring.Snap(0);
            ApplyFrame();
            return;
        }
        _minimalReturning = true;
        _minimalSink = sink;
        _minimalSinkSpring.Snap(sink);
        _minimalSinkSpring.Target = 0;
        _minimalSinkSpring.Response = 0.26;
        _minimalSinkSpring.DampingRatio = 1.0;
        _width.Snap(width); _height.Snap(height); _radius.Snap(Math.Max(0.05, radius));
        _width.Target = CompactWidth; _width.Response = 0.28; _width.DampingRatio = 1.0;
        _height.Target = CompactHeight; _height.Response = 0.28; _height.DampingRatio = 1.0;
        _radius.Target = CompactRadius; _radius.Response = 0.28; _radius.DampingRatio = 1.0;
        StartAnimating();
    }

    void FinishMinimalExit()
    {
        double elapsedMs = Environment.TickCount64 - _minimalStartedAt;
        _minimalPhase = MinimalPhase.None;
        _minimalElapsed = 0;
        _minimalPending = false;
        _minimalReturning = false;
        _minimalSink = 0;
        _minimalSinkSpring.Snap(0);
        _width.Snap(CompactWidth); _height.Snap(CompactHeight); _radius.Snap(CompactRadius);
        _exitSpring.Snap(0);
        Log.Info($"MusicIsland: retracted minimal in {elapsedMs:0}ms");
        if (_screenCovered) _hiddenByCovered = true;
        _minimalRing.SetRing(default, 0, 0, false, 0);
        HideAfterExit();
    }

    /// <summary>Animate off the top edge with the same critically damped 0.45s response as the Dock retract.</summary>
    void BeginExit()
    {
        if (_exiting) return;
        _minimalPending = false;
        _exiting = true;
        _exitStartedAt = Environment.TickCount64;
        _hoverOut.Stop();
        _pressedOnPill = false;
        if (_seeking) { _seeking = false; _progressHit.ReleaseMouseCapture(); }
        if (_expanded) SetExpanded(false, true);
        _progressTick.Stop();
        _exitSpring.Target = 1;
        _exitSpring.Response = 0.45;
        _exitSpring.DampingRatio = 1.0;
        // 退场途中仍保留每 80ms 的指针探针：指针追上胶囊时 Dock 可以把岛拉回来（FinishExit 才停）。
        StartAnimating();
    }

    void FinishExit()
    {
        Log.Info($"MusicIsland: retracted in {Environment.TickCount64 - _exitStartedAt}ms");
        HideAfterExit();
    }

    void HideAfterExit()
    {
        _exiting = false;
        _minimalPending = false;
        _exitSpring.Snap(0);
        _pressedOnPill = false;
        _shown = false;
        _expanded = false;
        _progressTick.Stop();
        _pointerWatch.Stop();
        StopAnimating();
        _material.Deactivate();
        Hide();
    }

    const double ExitDistanceDiu = TopMargin + CompactHeight + 16;

    double PlaybackRatio(DateTimeOffset now)
    {
        var track = _track;
        if (track is null || !track.HasTimeline || track.Duration.TotalSeconds <= 0) return 0;
        TimeSpan position;
        if (_seeking) position = TimeSpan.FromSeconds(track.Duration.TotalSeconds * _seekFraction);
        else if (now < _seekPreviewUntil) position = TimeSpan.FromSeconds(track.Duration.TotalSeconds * _seekPreviewFraction);
        else position = track.PositionAtNow(now);
        return Math.Clamp(position.TotalSeconds / track.Duration.TotalSeconds, 0, 1);
    }

    bool HasPlaybackTimeline() => _track is { HasTimeline: true, Duration.TotalSeconds: > 0 };

    /// <summary>One synchronous frame for the covered-mode Minimal exit (follow → pill-to-circle → shrink to top).</summary>
    void ApplyMinimalFrame()
    {
        double t = _minimalElapsed;
        double width, height, radius, plateTop;
        double morph = 0, shrinkE = 0;
        double compactOpacity, ringOpacity, coverSize, ringDiameter;
        if (t < IslandMinimal.FollowSeconds)
        {
            width = CompactWidth; height = CompactHeight; radius = CompactRadius; plateTop = TopMargin;
            compactOpacity = 1; ringOpacity = 0; coverSize = IslandMinimal.CoverDiameterDiu; ringDiameter = 0;
        }
        else if (t < IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds)
        {
            morph = Smooth(IslandMinimal.PhaseProgress(t, IslandMinimal.FollowSeconds, IslandMinimal.MorphSeconds));
            width = CompactWidth + (IslandMinimal.CircleDiameterDiu - CompactWidth) * morph;
            height = CompactHeight; radius = CompactRadius; plateTop = TopMargin;
            compactOpacity = 1 - Smooth(Math.Clamp(morph / 0.35, 0, 1));
            ringOpacity = Smooth(Math.Clamp((morph - 0.88) / 0.12, 0, 1));
            coverSize = IslandMinimal.CoverDiameterDiu;
            ringDiameter = IslandMinimal.CircleDiameterDiu;
        }
        else
        {
            double q = IslandMinimal.PhaseProgress(t,
                IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds, IslandMinimal.ShrinkSeconds);
            shrinkE = IslandMinimal.IosHomeExitCurve(q);
            double remain = 1 - shrinkE;
            double d = IslandMinimal.CircleDiameterDiu * remain;
            double stretch = IslandMinimal.SuctionStretch(shrinkE);
            width = d * (1 - IslandMinimal.SuctionStretchX * stretch);
            height = d * (1 + IslandMinimal.SuctionStretchY * stretch);
            radius = Math.Min(width, height) / 2;
            // 被顶边“吸进去”：中心比尺寸更早越过屏幕上沿，圆的上半部分被屏幕边缘裁掉。
            double centerY = TopMargin + IslandMinimal.CircleDiameterDiu / 2
                             - IslandMinimal.SuctionPullDistanceDiu * IslandMinimal.SuctionPull(shrinkE);
            plateTop = centerY - height / 2;
            morph = 1;
            compactOpacity = 0;
            ringOpacity = 1;
            coverSize = IslandMinimal.CoverDiameterDiu * remain;
            ringDiameter = Math.Min(width, height);
        }

        var plate = new Rect((StageWidth - width) / 2, plateTop, width, height);
        _currentPlate = plate;
        _currentRadius = radius;
        double shadowOpacity = shrinkE > 0 ? Math.Clamp((1 - shrinkE - 0.25) / 0.5, 0, 1) : 1;
        _glass.SetPlate(plate, radius, shadowOpacity);
        _contentLayer.Clip = Squircle.Create(plate, radius);
        _contentShift.Y = 0;
        Canvas.SetLeft(_hitArea, plate.Left);
        Canvas.SetTop(_hitArea, plate.Top);
        _hitArea.Width = Math.Max(0, width);
        _hitArea.Height = Math.Max(0, height);
        _hitArea.IsHitTestVisible = false;

        _compactView.Visibility = compactOpacity > 0.004 ? Visibility.Visible : Visibility.Collapsed;
        _compactView.Opacity = compactOpacity;
        _compactView.IsHitTestVisible = false;
        _expandedView.Visibility = Visibility.Collapsed;
        _expandedView.Opacity = 0;
        _expandedView.IsHitTestVisible = false;

        double size = Math.Max(0.01, coverSize);
        if (t < IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds)
        {
            double centerX = plate.X + width / 2, centerY = plate.Y + height / 2;
            Canvas.SetLeft(_morphCoverFrame, centerX - 98 * (1 - morph) - coverSize / 2);
            Canvas.SetTop(_morphCoverFrame, centerY - coverSize / 2);
        }
        else
        {
            Canvas.SetLeft(_morphCoverFrame, plate.X + (width - coverSize) / 2);
            Canvas.SetTop(_morphCoverFrame, plate.Y + (height - coverSize) / 2);
        }
        _morphCoverScale.ScaleX = _morphCoverScale.ScaleY = size / CoverBaseSize;
        SetCoverClipRatio(0.225 + 0.275 * morph);
        SetCoverScaling(true);
        // 声浪不在内容裁剪层里：必须在胶囊开始收窄前就淡完，否则会留在缩小中的胶囊右侧（“残留”）。
        // 它也不在 ApplyMinimalFrame 的其它几何里：从展开卡片直接进入覆盖退场时，必须把它摆回
        // 紧凑胶囊的槽位并重置缩放，否则 Follow 阶段会以展开坐标/1.25 倍挂在胶囊右边。
        Canvas.SetLeft(_morphBars, 316.4);
        Canvas.SetTop(_morphBars, 17);
        _morphBarsScale.ScaleX = _morphBarsScale.ScaleY = 1;
        double barsOpacity = t < IslandMinimal.FollowSeconds
            ? 1
            : t < IslandMinimal.FollowSeconds + IslandMinimal.MorphSeconds
                ? 1 - Smooth(Math.Clamp(morph / 0.16, 0, 1))
                : 0;
        _morphBars.Opacity = barsOpacity;
        _morphBars.Visibility = barsOpacity > 0.004 ? Visibility.Visible : Visibility.Collapsed;

        if (ringOpacity > 0.001 && ringDiameter > 0.01)
            _minimalRing.SetRing(new Point(plate.X + width / 2, plate.Y + height / 2), ringDiameter,
                PlaybackRatio(DateTimeOffset.UtcNow), HasPlaybackTimeline(), ringOpacity);
        else
            _minimalRing.SetRing(default, 0, 0, false, 0);

        UpdatePlacement();
        UpdateGlass();
        GlassMaterial.NoteOwnChange();
    }

    /// <summary>One synchronous frame: glass shape, content clip, hit area and crossfade from the same spring values.</summary>
    void ApplyFrame()
    {
        if (MinimalActive) { ApplyMinimalFrame(); return; }

        // Normal hover morph values.
        double wNormal = Math.Max(2, _width.Value);
        double hNormal = Math.Max(1, _height.Value);
        double rNormal = Math.Clamp(_radius.Value, 0, Math.Min(wNormal, hNormal) / 2);

        // Vertical yield amount (driven by Dock's own reveal spring). Geometry stays the normal island;
        // only the window position moves downward so the Dock remains the unobstructed primary chrome.
        double w = wNormal, h = hNormal, r = rNormal;

        // Leaving the screen (fullscreen/lock/media end): slide the actual glass, clip and shared elements
        // up through the top edge with the 0.45s critically damped retract spring. _minimalSink is only
        // non-zero while a reversed Minimal exit grows back from a shrunk circle near the top edge.
        double exit = Math.Clamp(_exitSpring.Value, 0, 1);
        double exitOffset = exit * ExitDistanceDiu;
        bool expandUp = (_embedded && _embeddedExpandUp) || _standaloneBottom;
        var localPlate = new Rect((StageWidth - w) / 2, TopMargin, w, h);
        // 向上展开时板底固定在舞台下沿，高度增长时板顶往上长；内容层整体跟着板顶平移。
        // 退场方向跟着贴附方向：顶部 Dock 向上滑出，底部 Dock 向下滑出。
        double shiftY = expandUp
            ? (StageHeight - TopMargin - h) - TopMargin + exitOffset
            : -exitOffset - TopMargin * _minimalSink;
        var plate = new Rect(localPlate.X, TopMargin + shiftY, w, h);
        _currentPlate = plate;
        _currentRadius = r;
        _glass.SetPlate(plate, r, 1);
        _contentLayer.Clip = Squircle.Create(localPlate, r);
        _contentShift.Y = shiftY;
        Canvas.SetLeft(_hitArea, plate.Left);
        Canvas.SetTop(_hitArea, plate.Top);
        _hitArea.Width = w;
        _hitArea.Height = h;
        // 滑出/收回途中保留命中层吞掉点击（是否展开由 CanClickCapsule 门控，运动途中完全忽略）；
        // 卡片里的按钮/进度条只在展开后接收输入。
        _hitArea.IsHitTestVisible = _shown && !_exiting && !_minimalReturning;

        double minimalness = _minimalReturning
            ? Math.Clamp((CompactWidth - w) / (CompactWidth - IslandMinimal.CircleDiameterDiu), 0, 1)
            : 0;
        double progress = Math.Clamp((wNormal - CompactWidth) / (ExpandedWidth - CompactWidth), 0, 1);
        // Keep content fully opaque while leaving: like the Dock, the whole capsule physically slides
        // through the top edge. Fading during the slide made the first fullscreen retract read as a
        // dissolve instead of a collapse.

        // Choreography modelled on SwiftUI Dynamic Island implementations:
        // compact copy fades quickly; expanded content enters with scale 0.8 -> 1 (top anchor) + opacity,
        // while the shared album art / equalizer interpolate geometry through the whole spring.
        double compactOpacity = 1 - Smooth(Math.Clamp(progress / 0.32, 0, 1));
        if (_minimalReturning) compactOpacity *= 1 - Smooth(minimalness);
        double enter = _minimalReturning ? 0 : Smooth(Math.Clamp((progress - 0.12) / 0.68, 0, 1));
        _compactView.Visibility = compactOpacity > 0.004 ? Visibility.Visible : Visibility.Collapsed;
        _compactView.Opacity = compactOpacity;
        _compactView.IsHitTestVisible = _shown && !_exiting && !_minimalReturning && compactOpacity > 0.35 && CanClickCapsule();
        _expandedView.Visibility = enter > 0.004 ? Visibility.Visible : Visibility.Collapsed;
        _expandedView.Opacity = enter;
        _expandedView.IsHitTestVisible = _shown && !_exiting && !_minimalReturning && _expanded && enter > 0.65;
        double scale = 0.8 + 0.2 * enter;
        _expandedScale.ScaleX = _expandedScale.ScaleY = scale;

        // matchedGeometryEffect equivalent: one cover 119,12,26 -> expanded 52,17,56;
        // one equalizer 316.4,17 -> expanded 381,35 scale1.25. Yielding is purely vertical.
        double coverSize = 26 + 30 * progress;
        double coverLeft = 119 - 67 * progress;
        double coverTop = 12 + 5 * progress + shiftY;
        if (_minimalReturning)
        {
            coverSize = IslandMinimal.CoverDiameterDiu * Math.Clamp(h / CompactHeight, 0, 1);
            double plateCenterX = plate.X + w / 2, plateCenterY = plate.Y + h / 2;
            coverLeft = plateCenterX - 98 * (1 - minimalness) - coverSize / 2;
            coverTop = plateCenterY - coverSize / 2;
        }
        double coverSizeSafe = Math.Max(0.01, coverSize);
        Canvas.SetLeft(_morphCoverFrame, coverLeft);
        Canvas.SetTop(_morphCoverFrame, coverTop);
        _morphCoverScale.ScaleX = _morphCoverScale.ScaleY = coverSizeSafe / CoverBaseSize;
        SetCoverClipRatio(0.225 + 0.275 * minimalness);
        SetCoverScaling(!_width.IsSettled || _minimalReturning);
        Canvas.SetLeft(_morphBars, 316.4 + 64.6 * progress);
        Canvas.SetTop(_morphBars, 17 + 18 * progress + shiftY);
        double barsScale = 1 + 0.25 * progress;
        _morphBarsScale.ScaleX = _morphBarsScale.ScaleY = barsScale;
        // 从 Minimal 小圆长回胶囊时，等胶囊宽到能完整容纳声浪再淡入，别让声浪先浮在玻璃外面。
        double barsOpacity = _minimalReturning
            ? Smooth(Math.Clamp((w - 218) / 18, 0, 1))
            : 1;
        _morphBars.Opacity = barsOpacity;
        _morphBars.Visibility = barsOpacity > 0.004 ? Visibility.Visible : Visibility.Collapsed;

        if (_minimalReturning && minimalness > 0.001)
        {
            double ringDiameter = Math.Min(w, h);
            _minimalRing.SetRing(new Point(plate.X + w / 2, plate.Y + h / 2), ringDiameter,
                PlaybackRatio(DateTimeOffset.UtcNow), HasPlaybackTimeline(), Smooth(minimalness));
        }
        else _minimalRing.SetRing(default, 0, 0, false, 0);

        // 先挪窗口、再摆玻璃：胶囊的屏幕矩形是按窗口此刻的位置算的，顺序反了副本会慢一帧。
        UpdatePlacement();
        UpdateGlass();
        // 这一帧胶囊、阴影可能有挪动：玻璃背后的探测下一次只对基线（板外面那一圈也有我们自己的像素）。
        GlassMaterial.NoteOwnChange();
    }

    public void Update(MediaTrack? track, BitmapSource? art, bool allowShow, Display display, double topOffsetDiu, bool screenCovered,
        bool embedded = false, bool expandUp = false, int embeddedCenterYPx = 0, bool atBottom = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => Update(track, art, allowShow, display, topOffsetDiu, screenCovered, embedded, expandUp, embeddedCenterYPx, atBottom)));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var previous = _track;
        _allowShow = allowShow;
        _display = display;
        _topOffsetDiu = Math.Max(0, topOffsetDiu);
        _screenCovered = screenCovered;
        _embedded = embedded;
        _embeddedExpandUp = embedded && expandUp;
        _embeddedCenterYPx = embeddedCenterYPx;
        bool bottom = atBottom && !embedded;
        bool bottomChanged = bottom != _standaloneBottom;
        _standaloneBottom = bottom;
        bool trackChanged = !ReferenceEquals(_track, track);
        bool artChanged = !ReferenceEquals(_art, art);
        if (track is not null)
        {
            if (track.State == MediaPlaybackState.Playing) _pausedSince = null;
            else if (previous is null || previous.State == MediaPlaybackState.Playing
                     || !string.Equals(previous.Identity, track.Identity, StringComparison.Ordinal) || _pausedSince is null)
                _pausedSince = now;
        }
        _track = track;
        if (trackChanged)
        {
            _timelineHold.Observe(track, now);
            ScheduleLayoutDeadline(now);
            ApplyTrack(now);
        }
        if (artChanged)
        {
            _art = art;
            ApplyArtwork();
        }
        RefreshVisibility(now);
        if (bottomChanged && _shown) ApplyFrame();
        else UpdatePlacement();
    }

    void ApplyTrack(DateTimeOffset now)
    {
        var track = _track;
        if (track is null) return;
        _compactTitle.Text = track.Title;
        _titleText.Text = track.Title;
        _artistText.Text = track.Artist;
        _artistText.Visibility = string.IsNullOrWhiteSpace(track.Artist) ? Visibility.Collapsed : Visibility.Visible;
        _previousButton.Visibility = track.CanPrevious ? Visibility.Visible : Visibility.Collapsed;
        _playButton.Visibility = track.CanToggle ? Visibility.Visible : Visibility.Collapsed;
        _nextButton.Visibility = track.CanNext ? Visibility.Visible : Visibility.Collapsed;
        _playButton.SetGlyph(track.State == MediaPlaybackState.Playing ? PauseGlyph : PlayGlyph);
        bool playing = track.State == MediaPlaybackState.Playing;
        _morphBars.SetPlaying(playing);
        _progressTrack.Cursor = track.CanSeek ? Cursors.Hand : Cursors.Arrow;
        UpdateTargetLayout(now);
        UpdateProgress(now);
        UpdateProgressTimer(now);
    }

    void UpdateTargetLayout(DateTimeOffset now)
    {
        var track = _track;
        if (track is null) return;
        bool timeline = track.HasTimeline || _timelineHold.Holds(now);
        bool controls = track.CanToggle || track.CanPrevious || track.CanNext;
        _progressRow.Visibility = timeline ? Visibility.Visible : Visibility.Collapsed;
        _controls.Visibility = controls ? Visibility.Visible : Visibility.Collapsed;
        double height = 84 + (timeline ? 34 : 0) + (controls ? 32 : 0);
        if (Math.Abs(_expandedTargetHeight - height) < 0.01) return;
        _expandedTargetHeight = height;
        _expandedView.Height = height - 20;
        // 只有真正展开着的时候才接受展开高度；收起过程中（_expanded 已是 false、宽度弹簧还在收）
        // 若曲目时间轴状态变化，绝不能把高度目标写回展开高度，否则宽度收到胶囊、高度又弹回展开高度，
        // 动画停下后岛就卡在“展开了一半”（用户 2026-12-20）。
        if (_expanded)
        {
            // Only the expanded height changes; keep width/radius where they are, settle height alone.
            _height.Target = height;
            _height.Response = 0.45; _height.DampingRatio = 1.0;
            if (_shown) StartAnimating();
        }
    }

    void ApplyArtwork()
    {
        var art = _art;
        _morphCover.Source = art;
        bool has = art is not null;
        _morphCover.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _morphPlaceholder.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        UpdateAccent(Theme.IsDark);
    }

    static Color ArtworkAccent(BitmapSource? art, bool dark)
    {
        if (art is null) return dark ? DefaultAccentDark : DefaultAccentLight;
        try
        {
            var converted = new FormatConvertedBitmap(art, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth, height = converted.PixelHeight;
            if (width <= 0 || height <= 0) return dark ? DefaultAccentDark : DefaultAccentLight;
            var pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);
            double r = 0, g = 0, b = 0; int n = 0;
            for (int i = 0; i + 3 < pixels.Length; i += 64)
            {
                if (pixels[i + 3] < 64) continue;
                b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; n++;
            }
            if (n == 0) return dark ? DefaultAccentDark : DefaultAccentLight;
            r /= n; g /= n; b /= n;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            if (max - min < 24) return dark ? Color.FromRgb(0xE7, 0xE9, 0xEF) : Color.FromRgb(0x5B, 0x5F, 0x6B);
            double k = (dark ? 238 : 170) / Math.Max(1, max), mid = (max + min) / 2;
            byte Boost(double v) => (byte)Math.Max(dark ? 74 : 46, Math.Min(255, (mid + (v - mid) * 1.35) * k));
            return Color.FromRgb(Boost(r), Boost(g), Boost(b));
        }
        catch
        {
            return dark ? DefaultAccentDark : DefaultAccentLight;
        }
    }

    void RefreshVisibility(DateTimeOffset now)
    {
        bool hasTrack = _track is { Title.Length: > 0 };
        bool linger = _pausedSince is { } paused && now - paused < PauseLinger;
        bool media = hasTrack && (_track!.State == MediaPlaybackState.Playing || linger);
        bool show = IslandVisibility.IsVisible(_allowShow, media, _screenCovered, _dockAmount);
        // 覆盖挡着、媒体又是活跃的：记成“因覆盖隐藏”，覆盖解除后要滑出来（即使之前从未露过面）。
        if (!show && _allowShow && media && _screenCovered) _hiddenByCovered = true;
        if (show)
        {
            if (!_shown)
            {
                // 覆盖解除后的“自己滑出来”：从顶部滑入常驻位（系统关闭动画时直接出现）。
                bool slideIn = _hiddenByCovered && !_screenCovered && IslandScreenState.AnimationsEnabled();
                _hiddenByCovered = false;
                _shown = true;
                _expanded = false;
                _pressedOnPill = false;
                _seeking = false;
                _seekPreviewUntil = default;
                _hoverOut.Stop();
                StopAnimating();
                _width.Snap(CompactWidth); _height.Snap(CompactHeight); _radius.Snap(CompactRadius);
                _minimalPending = false;
                _minimalReturning = false;
                _minimalSink = 0;
                _minimalSinkSpring.Snap(0);
                if (slideIn)
                {
                    _exitSpring.Snap(1);
                    _exitSpring.Target = 0;
                    _exitSpring.Response = 0.32;
                    _exitSpring.DampingRatio = 1.0;
                }
                else _exitSpring.Snap(0);
                ApplyFrame();
                Show();
                UpdatePlacement(force: true);
                UpdateGlass();
                _cursorOutsideSince = 0;
                _pointerWatch.Start();
                if (slideIn) StartAnimating();
            }
            else
            {
                // 覆盖模式下 Dock 刚开始收回时 dockReveal 仍在 0.12 阈值以上，公式仍判 show=true；
                // 这时普通媒体刷新（SMTC Changed / SyncMusicIsland）不能把正在进行的 Minimal 退场当成
                // “重新露出”而 Cancel 掉，否则会出现“缩成圆→又展开→再缩成圆才收起”。
                // 覆盖模式里真正的打断只由 SetDockYield 检测到 Dock 重新露出（amount 增大）来触发；
                // 覆盖解除（_screenCovered=false）才在这里取消退场/清掉待退场。
                if (!_screenCovered)
                {
                    _minimalPending = false;
                    if (MinimalActive) CancelMinimalExit();
                }
                if (!MinimalActive && (_exiting || _exitSpring.Target > 0 || _exitSpring.Value > 0.001))
                {
                    // Re-entering mid-retract: reverse from the current position and velocity, no jump.
                    if (_exiting) Log.Info($"MusicIsland: retract reversed after {Environment.TickCount64 - _exitStartedAt}ms");
                    _exiting = false;
                    _exitSpring.Target = 0;
                    _exitSpring.Response = 0.30;
                    _exitSpring.DampingRatio = 1.0;
                    StartAnimating();
                }
                _hiddenByCovered = false;
                UpdateTargetLayout(now);
                UpdateProgress(now);
                UpdateProgressTimer(now);
            }
        }
        else if (_shown && !_exiting && !MinimalActive && !_minimalReturning)
        {
            // 因为最大化/贴靠覆盖而收（Dock 还没露出来）：上面已记成“因覆盖隐藏”。
            // 覆盖模式走 Minimal 退场（缩成带封面/进度环的小圆 → 越来越小到顶隐藏）；
            // 其余（媒体结束/全屏等）仍用 0.45s 滑出。
            _hoverOut.Stop();
            _pressedOnPill = false;
            if (_seeking) { _seeking = false; _progressHit.ReleaseMouseCapture(); }
            if (_layoutDeadline.IsEnabled) _layoutDeadline.Stop();
            if (_screenCovered)
                StartMinimalExit();
            else
                BeginExit();
        }
        UpdateLingerTimer(now, hasTrack, linger);
    }

    void UpdateLingerTimer(DateTimeOffset now, bool hasTrack, bool linger)
    {
        _linger.Stop();
        if (!hasTrack || _track is null || _track.State == MediaPlaybackState.Playing || !linger || _pausedSince is not { } paused) return;
        double ms = (paused + PauseLinger - now).TotalMilliseconds + 40;
        if (ms < 50) ms = 50;
        _linger.Interval = TimeSpan.FromMilliseconds(ms);
        _linger.Start();
    }

    void ScheduleLayoutDeadline(DateTimeOffset now)
    {
        _layoutDeadline.Stop();
        var until = _timelineHold.UntilAt(now);
        if (until == default) return;
        double ms = (until - now).TotalMilliseconds + 60;
        if (ms < 50) ms = 50;
        _layoutDeadline.Interval = TimeSpan.FromMilliseconds(ms);
        _layoutDeadline.Start();
    }

    void UpdateProgress(DateTimeOffset now)
    {
        var track = _track;
        if (track is null) return;
        if (!track.HasTimeline)
        {
            _progressFill.Width = 0;
            _elapsedText.Text = "";
            _totalText.Text = "";
            return;
        }
        TimeSpan position;
        if (_seeking) position = TimeSpan.FromSeconds(track.Duration.TotalSeconds * _seekFraction);
        else if (now < _seekPreviewUntil) position = TimeSpan.FromSeconds(track.Duration.TotalSeconds * _seekPreviewFraction);
        else position = track.PositionAtNow(now);
        double width = _progressTrack.ActualWidth > 0 ? _progressTrack.ActualWidth : _progressHit.ActualWidth;
        double ratio = track.Duration.TotalSeconds > 0 ? Math.Clamp(position.TotalSeconds / track.Duration.TotalSeconds, 0, 1) : 0;
        _progressFill.Width = Math.Max(0, width * ratio);
        _elapsedText.Text = FormatTime(position);
        _totalText.Text = FormatTime(track.Duration);
    }

    void UpdateProgressTimer(DateTimeOffset now)
    {
        bool run = _shown && _expanded
                   && (_track is { State: MediaPlaybackState.Playing, HasTimeline: true } || now < _seekPreviewUntil);
        if (run) { if (!_progressTick.IsEnabled) _progressTick.Start(); }
        else _progressTick.Stop();
    }

    static string FormatTime(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}" : $"{value.Minutes}:{value.Seconds:00}";
    }

    void OnProgressDown(object sender, MouseButtonEventArgs e)
    {
        if (_track is not { CanSeek: true, HasTimeline: true } || !_shown || _expandedView.Opacity < 0.8) return;
        _seeking = true;
        _seekPreviewUntil = default;
        _progressHit.CaptureMouse();
        UpdateSeek(e.GetPosition(_progressHit).X);
        _progressTick.Start();
        e.Handled = true;
    }

    void OnProgressMove(object sender, MouseEventArgs e)
    {
        if (!_seeking || e.LeftButton != MouseButtonState.Pressed) return;
        UpdateSeek(e.GetPosition(_progressHit).X);
        e.Handled = true;
    }

    void OnProgressUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        UpdateSeek(e.GetPosition(_progressHit).X);
        _seeking = false;
        _progressHit.ReleaseMouseCapture();
        _seekPreviewFraction = _seekFraction;
        _seekPreviewUntil = DateTimeOffset.UtcNow.AddMilliseconds(900);
        _ = _media.SeekAsync(_seekPreviewFraction);
        UpdateProgress(DateTimeOffset.UtcNow);
        UpdateProgressTimer(DateTimeOffset.UtcNow);
        if (!_stage.IsMouseOver) _hoverOut.Start();
        e.Handled = true;
    }

    void UpdateSeek(double x)
    {
        double width = _progressTrack.ActualWidth > 0 ? _progressTrack.ActualWidth : _progressHit.ActualWidth;
        if (width <= 0) return;
        _seekFraction = Math.Clamp(x / width, 0, 1);
        UpdateProgress(DateTimeOffset.UtcNow);
    }

    /// <summary>True while the pill is actually on screen (not merely constructed).</summary>
    public bool IsShown => _shown && IsVisible;

    /// <summary>
    /// 指针在胶囊/展开卡片上（或正在拖动进度条）：Dock 据此保持不收起。
    /// 退场途中（_exiting）也算：指针追上正在滑走的胶囊时 Dock 可以反悔并把它拉回来。
    /// </summary>
    public bool IsPointerOverOrInteracting(int marginPx = 12) =>
        _shown && (_seeking || CursorOverPill(marginPx));

    /// <summary>Puts the pill back at the head of the topmost band without activating or moving it.</summary>
    public void EnsureTopmost()
    {
        if (!_topmost || _hwnd == IntPtr.Zero || !IsShown) return;
        uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
    }

    /// <summary>Sets whether the island stays in the topmost band; embedded-in-Dock mode follows the Dock.</summary>
    public void SetTopmost(bool topmost)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetTopmost(topmost)));
            return;
        }
        if (_topmost == topmost) return;
        _topmost = topmost;
        Topmost = topmost;
        if (_hwnd != IntPtr.Zero)
            SetWindowPos(_hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>
    /// Checks the live z-order above us: is another visible, non-cloaked, topmost window of another process
    /// overlapping the CURRENT pill rectangle (not just the transparent stage)? Used to re-raise only when
    /// genuinely covered, instead of blindly calling SetWindowPos every heartbeat.
    /// </summary>
    /// <summary>Where the top-centred pill will be, even before the window is shown; used only for conflict prediction.</summary>
    public static RECT CompactScreenRect(Display display, double topOffsetDiu = 0, bool atBottom = false)
    {
        double scale = display.Scale > 0 ? display.Scale : 1;
        int stageW = (int)Math.Round(StageWidth * scale), stageH = (int)Math.Round(StageHeight * scale);
        int left = atBottom
            ? display.Work.Left + (display.Work.Width - stageW) / 2
            : display.Bounds.Left + (display.Bounds.Width - stageW) / 2;
        int top = atBottom
            ? display.Work.Bottom - stageH
            : display.Work.Top + (int)Math.Round(topOffsetDiu * scale);
        int x = left + (int)Math.Round((StageWidth - CompactWidth) / 2 * scale);
        int y = atBottom
            ? top + (int)Math.Round((StageHeight - TopMargin - CompactHeight) * scale)
            : top + (int)Math.Round(TopMargin * scale);
        return new RECT(x, y, x + (int)Math.Round(CompactWidth * scale), y + (int)Math.Round(CompactHeight * scale));
    }

    /// <summary>Physical screen rectangle of the pill currently drawn (for shell-overlay conflict checks).</summary>
    public RECT ScreenPillRectPx()
    {
        // While hidden (e.g. already yielding to a popup), predict its returning compact rect so the
        // overlap decision remains stable instead of flapping visible -> hidden -> visible.
        if (!_shown) return CompactScreenRect(_display, _topOffsetDiu, _standaloneBottom);
        if (_hwnd == IntPtr.Zero || !GetWindowRect(_hwnd, out var window) || window.Width <= 0 || window.Height <= 0) return default;
        int left = window.Left + (int)Math.Floor(_currentPlate.Left * window.Width / StageWidth);
        int top = window.Top + (int)Math.Floor(_currentPlate.Top * window.Height / StageHeight);
        int right = window.Left + (int)Math.Ceiling(_currentPlate.Right * window.Width / StageWidth);
        int bottom = window.Top + (int)Math.Ceiling(_currentPlate.Bottom * window.Height / StageHeight);
        return new RECT(left, top, right, bottom);
    }

    /// <summary>
    /// Stable conflict rectangle for overlay/popup yielding: union of the compact home rect (where the pill
    /// lives at rest or when hidden) and the currently drawn plate (expanded card / sliding pill).
    /// Using only the live plate let a retracting island move out of an overlapping popup, which reopened the
    /// gate and immediately reversed the retract (125ms flapping while a menu covered the pill).
    /// </summary>
    public RECT ScreenConflictRectPx()
    {
        var home = CompactScreenRect(_display, _topOffsetDiu, _standaloneBottom);
        if (!_shown) return home;
        var pill = ScreenPillRectPx();
        if (pill.Width <= 0 || pill.Height <= 0) return home;
        return new RECT(
            Math.Min(home.Left, pill.Left), Math.Min(home.Top, pill.Top),
            Math.Max(home.Right, pill.Right), Math.Max(home.Bottom, pill.Bottom));
    }

    /// <summary>置顶标志还在不在：会被外部的 HWND_NOTOPMOST 摘掉（截图脚本干过），掉了就得由 Dock 重申。</summary>
    public bool LostTopmost =>
        _topmost && _hwnd != IntPtr.Zero && ((long)GetWindowLongPtr(_hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0;

    public bool IsCoveredByOtherTopmost()
    {
        if (!_topmost || _hwnd == IntPtr.Zero || !IsShown) return false;
        var pill = ScreenPillRectPx();
        if (pill.Width <= 0 || pill.Height <= 0) return false;
        int left = pill.Left, top = pill.Top, right = pill.Right, bottom = pill.Bottom;
        uint self = (uint)Environment.ProcessId;
        for (var h = MacDock.Interop.NativeMethods.GetWindow(_hwnd, GW_HWNDPREV); h != IntPtr.Zero; h = MacDock.Interop.NativeMethods.GetWindow(h, GW_HWNDPREV))
        {
            if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) continue;
            if (((long)GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) continue;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self) continue;
            if (!GetWindowRect(h, out var other) || other.Width <= 0 || other.Height <= 0) continue;
            if (other.Left < right && other.Right > left && other.Top < bottom && other.Bottom > top) return true;
        }
        return false;
    }

    /// <summary>
    /// 是否有别的**应用**置顶窗口排在岛上面（哪怕现在还没在矩形上重叠）。
    /// ZCode 这类 WS_EX_TOPMOST 窗口窗口化时不压岛，但一旦最大化就会瞬间盖住岛；必须提前把岛排回它上面，
    /// 否则最大化那一瞬间会露一帧覆盖。系统外壳（任务栏/开始菜单/输入法）不算。
    /// </summary>
    public bool HasOtherTopmostAbove()
    {
        if (!_topmost || _hwnd == IntPtr.Zero || !IsShown) return false;
        uint self = (uint)Environment.ProcessId;
        for (var h = MacDock.Interop.NativeMethods.GetWindow(_hwnd, GW_HWNDPREV); h != IntPtr.Zero; h = MacDock.Interop.NativeMethods.GetWindow(h, GW_HWNDPREV))
        {
            if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) continue;
            if (((long)GetWindowLongPtr(h, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) continue;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self) continue;
            if (OverlayApps.IsShellHostClass(GetClassName(h))) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Dock is the primary top chrome. amount (0..1) comes from Dock's own reveal spring; while it rises
    /// the island collapses (if expanded) and glides straight DOWN to the given screen-pixel centre Y,
    /// staying horizontally centred under the Dock. When the Dock retracts it glides back up and is a
    /// complete normal capsule again. No side satellite and no horizontal displacement.
    /// </summary>
    /// <summary>任务栏在顶部（A1）：把胶囊钉在 Dock 内侧；Dock 每帧滑动时由 Dock 调用更新锚点。</summary>
    public void SetEmbeddedPlacement(bool embedded, bool expandUp, int centerYPx)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetEmbeddedPlacement(embedded, expandUp, centerYPx)));
            return;
        }
        bool expand = embedded && expandUp;
        bool changed = embedded != _embedded || expand != _embeddedExpandUp || (embedded && Math.Abs(centerYPx - _embeddedCenterYPx) > 0);
        if (!changed) return;
        _embedded = embedded;
        _embeddedExpandUp = expand;
        _embeddedCenterYPx = centerYPx;
        if (embedded)
        {
            _dockAmount = 0;
            _dockYieldCenterYPx = 0;
            _expandBelowDock = false;
        }
        if (_shown) ApplyFrame();
        else _placementKey = "";
    }

    public void SetDockYield(double amount, double yieldCenterYPx, bool allowExpandBelowDock)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetDockYield(amount, yieldCenterYPx, allowExpandBelowDock)));
            return;
        }
        amount = Math.Clamp(amount, 0, 1);
        bool amountChanged = Math.Abs(amount - _dockAmount) >= 0.00001;
        bool anchorChanged = amount > 0.0001 && Math.Abs(yieldCenterYPx - _dockYieldCenterYPx) > 0.1;
        bool pinnedChanged = allowExpandBelowDock != _expandBelowDock;
        if (!amountChanged && !anchorChanged && !pinnedChanged) return;
        double previousAmount = _dockAmount;
        _dockYieldCenterYPx = yieldCenterYPx;
        _dockAmount = amount;
        bool wasPinned = _expandBelowDock;
        _expandBelowDock = allowExpandBelowDock;
        // 普通 Dock 从藏着开始露出时，收掉还在展开的卡片；桌面常驻 Dock 仍允许在它下方展开。
        if (previousAmount <= 0.001 && amount > 0.001 && !_expandBelowDock && !_screenCovered && _expanded)
            SetExpanded(false, animate: true);
        // 桌面常驻 Dock 的锁解除（有窗口出现）时，之前在下方的展开卡片重新收成胶囊。
        if (wasPinned && !allowExpandBelowDock && _expanded && !_screenCovered)
            SetExpanded(false, animate: true);
        if (_screenCovered && _shown)
        {
            bool retracting = amount < previousAmount - 0.0001;
            bool revealing = amount > previousAmount + 0.0001;
            // Dock 一开始收回就启动 Minimal 退场；Dock 又露出来则从当前几何长回胶囊。
            if (retracting && !_exiting && !MinimalActive && !_minimalReturning) StartMinimalExit();
            else if (revealing)
            {
                if (MinimalActive) CancelMinimalExit();
                else if (_minimalPending) _minimalPending = false;
            }
        }
        // 最大化覆盖时岛随 Dock 显隐：只在跨越“露出/收起阈值”的那一帧重算可见性。
        if (_screenCovered &&
            (previousAmount <= IslandVisibility.CoveredDockReveal) != (amount <= IslandVisibility.CoveredDockReveal))
            RefreshVisibility(DateTimeOffset.UtcNow);
        if (_shown && !_exiting)
            ApplyFrame();
    }

    /// <summary>Is the system cursor currently inside the drawn pill (or 8px padding)?</summary>
    bool CursorOverPill(int marginPx = 8)
    {
        if (_hwnd == IntPtr.Zero || !GetCursorPos(out var pt)) return false;
        var r = ScreenPillRectPx();
        return r.Width > 0 && r.Height > 0
            && pt.X >= r.Left - marginPx && pt.X <= r.Right + marginPx
            && pt.Y >= r.Top - marginPx && pt.Y <= r.Bottom + marginPx;
    }

    void UpdatePlacement(bool force = false)
    {
        if (_hwnd == IntPtr.Zero || _display.Scale <= 0 || !_shown) return;
        double scale = _display.Scale;
        int width = (int)Math.Round(StageWidth * scale), height = (int)Math.Round(StageHeight * scale);
        double normalCenterX = _display.Bounds.Left + _display.Bounds.Width / 2.0;
        double normalCenterY = _display.Work.Top + (_topOffsetDiu + TopMargin + CompactHeight / 2) * scale;
        double centerX = normalCenterX, centerY = normalCenterY;
        double localCenterY = TopMargin + CompactHeight / 2;
        if (_embedded)
        {
            // 贴 Dock 内侧：X 用 Dock 所在工作区中心（左右任务栏时 Dock 也按 WorkArea 居中）。
            centerX = _display.Work.Left + _display.Work.Width / 2.0;
            centerY = _embeddedCenterYPx;
            if (_embeddedExpandUp) localCenterY = StageHeight - TopMargin - CompactHeight / 2;
        }
        else if (_standaloneBottom)
        {
            // 强制屏幕底部：工作区底边上方 7 DIU，胶囊贴舞台下沿、卡片向上展开。
            centerX = _display.Work.Left + _display.Work.Width / 2.0;
            centerY = _display.Work.Bottom - (_topOffsetDiu + TopMargin + CompactHeight / 2) * scale;
            localCenterY = StageHeight - TopMargin - CompactHeight / 2;
        }
        else if (_dockAmount > 0)
        {
            // Only Y changes. X remains the display centre. Dock passes the live required centre Y
            // (current plate bottom + gap + half pill); never go higher than the normal top position.
            centerY = Math.Max(normalCenterY, _dockYieldCenterYPx);
        }
        int left = (int)Math.Round(centerX - StageWidth / 2 * scale);
        int top = (int)Math.Round(centerY - localCenterY * scale);
        string key = width + "x" + height + "@" + left + "," + top;
        if (!force && key == _placementKey) return;
        _placementKey = key;
        _windowLeft = left;
        _windowTop = top;
        _windowPlaced = true;
        // 让位时每帧都要挪窗：平时不带 z 序改动，只在真丢了置顶时把自己提回去。
        bool lost = LostTopmost;
        SetWindowPos(_hwnd, IntPtr.Zero, left, top, width, height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOZORDER);
        if (lost)
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        MakeToolWindow(_hwnd);
        BackdropWatch.Start();
        BackdropWatch.Changed += OnBackdropChanged;
        BackdropWatch.Moved += OnBackdropMoved;
        UpdatePlacement(force: true);
    }

    void StopTimers()
    {
        _hoverOut.Stop(); _linger.Stop(); _layoutDeadline.Stop(); _progressTick.Stop(); _pointerWatch.Stop();
    }

    /// <summary>Draws the island's glass in the island's own render tree: the still liquid-glass copy (once the backdrop is still),
    /// the shared five-layer glass recipe (body gradient, sheen, shade, inner bevel, outer rim) with the island's own face colours.</summary>
    sealed class GlassPlateVisual : FrameworkElement
    {
        Rect _plate;
        double _radius;
        bool _themeSet;
        bool _dark;
        int _tint;
        // 背后静止后盖在系统模糊上的液态玻璃副本（见 GlassMaterial）；透明度为 0 时什么都不画。
        WriteableBitmap? _material;
        Rect _materialRect;
        double _materialOpacity;

        public GlassPlateVisual()
        {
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
            _themeSet = true;
            InvalidateVisual();
        }

        /// <summary>墨水层的自适应档位（<see cref="GlassStyle.TintLevel"/>）：底座越亮，深色墨水越厚 / 浅色墨水越薄。</summary>
        public void SetTint(int tint)
        {
            if (tint == _tint) return;
            _tint = tint;
            InvalidateVisual();
        }

        double _shadowOpacity = 1;

        public void SetPlate(Rect plate, double radius, double shadowOpacity = 1)
        {
            if (_plate == plate && Math.Abs(_radius - radius) < 0.001
                && Math.Abs(_shadowOpacity - shadowOpacity) < 0.001) return;
            _plate = plate; _radius = radius; _shadowOpacity = Math.Clamp(shadowOpacity, 0, 1);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_themeSet || _plate.Width <= 0 || _plate.Height <= 0) return;

            if (_shadowOpacity > 0.001)
            {
                dc.PushOpacity(_shadowOpacity);
                GlassStyle.PaintShadows(dc, _plate, _radius, _dark);
                dc.Pop();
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

            GlassStyle.PaintGlass(dc, _plate, _radius, _dark, island: true, tint: _tint);
        }
    }

    /// <summary>
    /// Minimal 小圆里的播放进度环：底环（封面主色低透明度）始终在；有播放时长时再叠一段主色进度弧。
    /// 环的尺寸随小圆一起缩放，越缩越细直到消失。
    /// </summary>
    sealed class MinimalRingVisual : FrameworkElement
    {
        Point _center;
        double _diameter, _progress, _opacity;
        bool _hasTimeline;
        Color _accent = DefaultAccentDark;

        public void SetAccent(Color accent)
        {
            if (_accent == accent) return;
            _accent = accent;
            InvalidateVisual();
        }

        public void SetRing(Point center, double diameter, double progress, bool hasTimeline, double opacity)
        {
            opacity = Math.Clamp(opacity, 0, 1);
            if (_center == center && Math.Abs(_diameter - diameter) < 0.01
                && Math.Abs(_progress - progress) < 0.0005 && _hasTimeline == hasTimeline
                && Math.Abs(_opacity - opacity) < 0.001) return;
            _center = center; _diameter = diameter; _progress = Math.Clamp(progress, 0, 1);
            _hasTimeline = hasTimeline; _opacity = opacity;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_opacity <= 0.001 || _diameter <= 0.5) return;
            double scale = _diameter / IslandMinimal.CircleDiameterDiu;
            double radius = IslandMinimal.RingRadiusDiu * scale;
            double stroke = IslandMinimal.RingStrokeDiu * scale;
            if (radius <= stroke / 2 || stroke <= 0.05) return;

            byte TrackAlpha() => (byte)Math.Round(255 * 0.28 * _opacity);
            var trackBrush = new SolidColorBrush(Color.FromArgb(TrackAlpha(), _accent.R, _accent.G, _accent.B));
            trackBrush.Freeze();
            var trackPen = new Pen(trackBrush, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            trackPen.Freeze();
            dc.DrawEllipse(null, trackPen, _center, radius, radius);

            if (!_hasTimeline || _progress <= 0.001) return;
            byte ArcAlpha() => (byte)Math.Round(255 * _opacity);
            var arcBrush = new SolidColorBrush(Color.FromArgb(ArcAlpha(), _accent.R, _accent.G, _accent.B));
            arcBrush.Freeze();
            var arcPen = new Pen(arcBrush, stroke)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
            };
            arcPen.Freeze();
            double sweep = _progress * 360;
            if (sweep >= 359.9)
            {
                dc.DrawEllipse(null, arcPen, _center, radius, radius);
                return;
            }
            double a0 = -Math.PI / 2;
            double a1 = a0 + sweep * Math.PI / 180;
            var p0 = new Point(_center.X + radius * Math.Cos(a0), _center.Y + radius * Math.Sin(a0));
            var p1 = new Point(_center.X + radius * Math.Cos(a1), _center.Y + radius * Math.Sin(a1));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(p0, false, false);
                ctx.ArcTo(p1, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, arcPen, geo);
        }
    }

    sealed class EqualizerVisual : StackPanel
    {
        static readonly double[] Rest = [0.34, 0.62, 0.46, 0.30];
        static readonly double[] Periods = [0.42, 0.55, 0.37, 0.50];
        readonly SquircleSurface[] _bars = new SquircleSurface[4];
        readonly ScaleTransform[] _scales = new ScaleTransform[4];

        public EqualizerVisual(double height, double barWidth, double gap)
        {
            Orientation = Orientation.Horizontal;
            Height = height;
            IsHitTestVisible = false;
            for (int i = 0; i < 4; i++)
            {
                var scale = new ScaleTransform(1, Rest[i]);
                var bar = new SquircleSurface
                {
                    Width = barWidth, Height = height, Radius = barWidth / 2,
                    RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = scale,
                    Margin = new Thickness(i == 0 ? 0 : gap, 0, i == 3 ? 0 : gap, 0),
                };
                _bars[i] = bar; _scales[i] = scale;
                Children.Add(bar);
            }
            SetColor(DefaultAccentDark);
        }

        public void SetColor(Color color)
        {
            var brush = Frozen(color);
            foreach (var bar in _bars) bar.Background = brush;
        }

        public void SetPlaying(bool playing)
        {
            Opacity = playing ? 1 : 0.55;
            for (int i = 0; i < _bars.Length; i++)
            {
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _scales[i].ScaleY = Rest[i];
                if (!playing) continue;
                var animation = new DoubleAnimation(0.22, 1.0, TimeSpan.FromSeconds(Periods[i]))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                Timeline.SetDesiredFrameRate(animation, 24);
                _scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            }
        }
    }

    sealed class IslandButton : SquircleSurface
    {
        readonly TextBlock _glyph;
        Brush _hover = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

        public IslandButton(string glyph, double glyphSize, double box, Action click)
        {
            Width = box; Height = box; Radius = box / 2;
            Background = Brushes.Transparent; Cursor = Cursors.Hand;
            Child = _glyph = new TextBlock
            {
                Text = glyph, FontFamily = Typo.Icons, FontSize = glyphSize,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            MouseEnter += (_, _) => Background = _hover;
            MouseLeave += (_, _) => Background = Brushes.Transparent;
            MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
        }

        public void SetGlyph(string glyph) => _glyph.Text = glyph;

        public void SetTheme(Brush foreground, Brush hover)
        {
            _glyph.Foreground = foreground;
            _hover = hover;
            Background = Brushes.Transparent;
        }
    }
}

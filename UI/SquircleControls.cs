using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>设置页与自绘控件的调色板（深/浅主题一套；高对比度时改用系统色；圆角一律走 <see cref="Squircle"/>）。</summary>
internal sealed class UiTheme
{
    public bool Dark { get; }
    public bool HighContrast { get; }
    public Brush Window { get; }
    public Brush Card { get; }
    public Brush Field { get; }
    public Brush FieldHover { get; }
    public Brush Border { get; }
    public Brush Divider { get; }
    public Brush Text { get; }
    public Brush Muted { get; }
    public Brush Accent { get; }
    public Brush AccentHover { get; }
    public Brush AccentPressed { get; }
    public Brush AccentSoft { get; }
    /// <summary>强调色填充上的文字：深色主题用深字（白字在亮紫上只有 3.44:1，不达 4.5:1）。</summary>
    public Brush AccentText { get; }
    public Brush Danger { get; }
    /// <summary>强调色按钮上的键盘焦点环（与强调色底区分）。</summary>
    public Brush FocusRing { get; }
    public Brush TrackOff { get; }
    public Brush Thumb { get; }
    public Brush RowHover { get; }
    public Brush RowPressed { get; }
    public Brush FieldPressed { get; }
    public Brush CloseHover { get; }
    public bool IsDark => Dark;

    public UiTheme(bool dark)
    {
        Dark = dark;
        HighContrast = SystemParameters.HighContrast;
        if (HighContrast)
        {
            // Windows 高对比度主题：不用硬编码颜色，全部跟随系统调色板，否则黑底白字主题下会看不见。
            Window = SystemColors.WindowBrush;
            Card = SystemColors.WindowBrush;
            Field = SystemColors.ControlBrush;
            FieldHover = SystemColors.ControlDarkBrush;
            FieldPressed = SystemColors.ControlDarkBrush;
            Border = SystemColors.WindowTextBrush;
            Divider = SystemColors.WindowTextBrush;
            Text = SystemColors.WindowTextBrush;
            Muted = SystemColors.GrayTextBrush;
            Accent = SystemColors.HighlightBrush;
            AccentHover = SystemColors.HighlightBrush;
            AccentPressed = SystemColors.HighlightBrush;
            AccentSoft = Alpha(SystemColors.HighlightColor, 0x40);
            AccentText = SystemColors.HighlightTextBrush;
            TrackOff = SystemColors.GrayTextBrush;
            Thumb = SystemColors.WindowBrush;
            RowHover = Alpha(SystemColors.HighlightColor, 0x30);
            RowPressed = Alpha(SystemColors.HighlightColor, 0x50);
            CloseHover = SystemColors.ControlBrush;
            Danger = SystemColors.WindowTextBrush;
            FocusRing = SystemColors.WindowTextBrush;
            return;
        }
        // 对比度只加在输入边界/焦点/状态上；卡片不再描边，关闭轨道回到轻量值（上一轮拉太狠导致线框感）。
        Window = Solid(dark ? 0xFF1A1A1D : 0xFFF2F2F5);
        Card = Solid(dark ? 0xFF242428 : 0xFFFFFFFF);
        Field = Solid(dark ? 0xFF2D2D33 : 0xFFF0F0F4);
        FieldHover = Solid(dark ? 0xFF36363D : 0xFFE8E8EE);
        FieldPressed = Solid(dark ? 0xFF40404A : 0xFFDEDEE6);
        Border = Solid(dark ? 0xFF4E4E5A : 0xFFD0D0DA);
        Divider = Solid(dark ? 0xFF303037 : 0xFFEEEEF2);
        Text = Solid(dark ? 0xFFF4F4F6 : 0xFF1D1D20);
        Muted = Solid(dark ? 0xFFAEAEB8 : 0xFF5E5E68);
        Accent = Solid(dark ? 0xFF9384FF : 0xFF6B58E8);
        AccentHover = Solid(dark ? 0xFFA79BFF : 0xFF5C49DB);
        AccentPressed = Solid(dark ? 0xFF8575F0 : 0xFF4F3EC9);
        AccentSoft = Solid(dark ? 0x359384FF : 0x246B58E8);
        AccentText = Solid(dark ? 0xFF14121F : 0xFFFFFFFF);
        TrackOff = Solid(dark ? 0xFF4E4E5A : 0xFFC7C7D2);
        Thumb = Solid(0xFFFFFFFF);
        RowHover = Solid(dark ? 0x24FFFFFF : 0x12000000);
        RowPressed = Solid(dark ? 0x33FFFFFF : 0x1C000000);
        CloseHover = Solid(dark ? 0xFF3A3A42 : 0xFFE8E8EE);
        Danger = Solid(dark ? 0xFFFF8A8A : 0xFFB3261E);
        FocusRing = Solid(dark ? 0xFFFFFFFF : 0xFF1D1D20);
    }

    static Brush Solid(long argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    static Brush Alpha(Color c, byte a)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// 自绘开关（macOS 风格）：轨道和滑块都用 <see cref="Squircle.Create"/>。
/// 不用 WPF CheckBox 模板，避免系统默认样式在深色窗口里发白。
/// </summary>
internal sealed class SquircleToggle : FrameworkElement
{
    public static readonly DependencyProperty KnobProperty = DependencyProperty.Register(
        nameof(Knob), typeof(double), typeof(SquircleToggle),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    readonly UiTheme _theme;
    bool _checked;
    bool _hover;
    bool _pressed;
    bool _showFocusRing;

    public event EventHandler? Changed;

    public SquircleToggle(UiTheme theme, bool isChecked = false)
    {
        _theme = theme;
        _checked = isChecked;
        Width = 44;
        Height = 24;
        Focusable = true;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        Knob = isChecked ? 1 : 0;
        MouseEnter += (_, _) => { _hover = true; InvalidateVisual(); };
        MouseLeave += (_, _) => { _hover = false; InvalidateVisual(); };
    }

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            bool old = _checked;
            _checked = value;
            Animate(value ? 1 : 0);
            (UIElementAutomationPeer.FromElement(this) as SquircleTogglePeer)?.NotifyToggle(old, value);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    double Knob
    {
        get => (double)GetValue(KnobProperty);
        set => SetValue(KnobProperty, value);
    }

    void Toggle() => IsChecked = !_checked;

    void Animate(double target)
    {
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation) { Knob = target; return; }
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        BeginAnimation(KnobProperty, animation);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var trackColor = _checked ? _theme.Accent : _theme.TrackOff;
        var track = new Rect(0, 0, w, h);
        dc.DrawGeometry(trackColor, null, Squircle.Create(track, h / 2));

        double knobSize = h - 6;
        double x = 3 + Math.Clamp(Knob, 0, 1) * (w - knobSize - 6);
        var knobRect = new Rect(x, 3, knobSize, knobSize);
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(_hover ? (byte)0x55 : (byte)0x28, 0, 0, 0)), 1);
        pen.Freeze();
        dc.DrawGeometry(_theme.Thumb, pen, Squircle.Create(knobRect, knobSize / 2));

        // 键盘焦点环：和滑块一样只在键盘操作时出现，鼠标点击不显示。
        if (IsKeyboardFocused && _showFocusRing)
        {
            var ringPen = new Pen(_theme.Accent, 2) { LineJoin = PenLineJoin.Round };
            ringPen.Freeze();
            var ring = new Rect(-3, -3, w + 6, h + 6);
            dc.DrawGeometry(null, ringPen, Squircle.Create(ring, (h + 6) / 2));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _showFocusRing = false;
        Focus();
        if (IsEnabled)
        {
            _pressed = true;
            CaptureMouse();
        }
        InvalidateVisual();
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool toggle = _pressed && IsEnabled && IsMouseOver;
        _pressed = false;
        ReleaseMouseCapture();
        if (toggle)
        {
            e.Handled = true;
            Toggle();
        }
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _pressed = false;
        base.OnLostMouseCapture(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = Keyboard.IsKeyDown(Key.Tab);
        InvalidateVisual();
        base.OnGotKeyboardFocus(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = false;
        InvalidateVisual();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            if (e.IsRepeat) { e.Handled = true; return; }   // 按住不放不回连续切换
            _showFocusRing = true;
            Toggle();
            InvalidateVisual();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    internal void ToggleFromAutomation()
    {
        if (IsEnabled) Toggle();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SquircleTogglePeer(this);
}

/// <summary>开关的屏幕阅读器桥接：对外暴露 CheckBox 语义与 TogglePattern。</summary>
internal sealed class SquircleTogglePeer : FrameworkElementAutomationPeer, IToggleProvider
{
    public SquircleTogglePeer(SquircleToggle owner) : base(owner) { }

    SquircleToggle Target => (SquircleToggle)base.Owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.CheckBox;

    protected override string GetClassNameCore() => "SquircleToggle";

    protected override bool IsControlElementCore() => true;

    public ToggleState ToggleState => Target.IsChecked ? ToggleState.On : ToggleState.Off;

    internal void NotifyToggle(bool oldValue, bool newValue) =>
        RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty,
            oldValue ? ToggleState.On : ToggleState.Off, newValue ? ToggleState.On : ToggleState.Off);

    public void Toggle()
    {
        if (!Target.IsEnabled) throw new ElementNotEnabledException();
        Dispatcher.BeginInvoke(new Action(Target.ToggleFromAutomation));
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Toggle ? this : base.GetPattern(patternInterface);
}

/// <summary>自绘滑块：4px 胶囊轨道 + 强调色已划过部分 + 圆形滑块，全部用 Squircle 轮廓。</summary>
internal sealed class SquircleSlider : FrameworkElement
{
    readonly UiTheme _theme;
    double _value;
    bool _dragging;
    bool _hover;
    bool _showFocusRing;

    public event EventHandler? ValueChanged;

    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    public double Step { get; set; } = 1;

    public SquircleSlider(UiTheme theme)
    {
        _theme = theme;
        Height = 24;
        MinWidth = 80;
        Focusable = true;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
    }

    public double Value
    {
        get => _value;
        set => SetValue(value, notify: false);
    }

    public void SetValue(double value, bool notify = true)
    {
        double clamped = Math.Clamp(value, Minimum, Maximum);
        if (Step > 0) clamped = Math.Round((clamped - Minimum) / Step, MidpointRounding.AwayFromZero) * Step + Minimum;
        clamped = Math.Clamp(clamped, Minimum, Maximum);
        if (Math.Abs(clamped - _value) < 1e-9) return;
        double old = _value;
        _value = clamped;
        InvalidateVisual();
        (UIElementAutomationPeer.FromElement(this) as SquircleSliderPeer)?.NotifyValue(old, clamped);
        if (notify) ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    const double Pad = 8;
    double TrackWidth => Math.Max(0, ActualWidth - Pad * 2);
    double Fraction => Maximum > Minimum ? Math.Clamp((_value - Minimum) / (Maximum - Minimum), 0, 1) : 0;

    void UpdateFromX(double x)
    {
        double width = TrackWidth;
        if (width <= 0) return;
        double f = Math.Clamp((x - Pad) / width, 0, 1);
        SetValue(Minimum + f * (Maximum - Minimum));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double cy = h / 2;
        double width = TrackWidth;
        var track = new Rect(Pad, cy - 2, width, 4);
        dc.DrawGeometry(_theme.TrackOff, null, Squircle.Create(track, 2));

        double f = Fraction;
        double fillWidth = width * f;
        if (fillWidth > 0.1)
        {
            var fill = new Rect(Pad, cy - 2, fillWidth, 4);
            dc.DrawGeometry(_theme.Accent, null, Squircle.Create(fill, Math.Min(2, fillWidth / 2)));
        }

        double thumb = _dragging || _hover ? 18 : 16;
        double cx = Pad + width * f;
        var knob = new Rect(cx - thumb / 2, cy - thumb / 2, thumb, thumb);
        var border = new SolidColorBrush(Color.FromArgb((byte)(_theme.IsDark ? 0x50 : 0x28), 0, 0, 0));
        border.Freeze();
        dc.DrawGeometry(_theme.Thumb, new Pen(border, 1), Squircle.Create(knob, thumb / 2));
        // Apple HIG：轨道只有“最小值到 thumb”这一段填强调色；键盘焦点提示应围绕 thumb，
        // 不能在整条轨道外再描一圈强调色（那会把整条轨道看起来像已填满，是之前的 bug）。
        if (IsKeyboardFocused && _showFocusRing)
        {
            double ringSize = thumb + 8;
            var ring = new Pen(_theme.Accent, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            ring.Freeze();
            dc.DrawGeometry(null, ring, Squircle.Create(new Rect(cx - ringSize / 2, cy - ringSize / 2, ringSize, ringSize), ringSize / 2));
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        // 鼠标点滑块会 Focus() 但不该显示键盘焦点环；Tab 导航进入或后续方向键操作才显示。
        _showFocusRing = Keyboard.IsKeyDown(Key.Tab);
        base.OnGotKeyboardFocus(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = false;
        InvalidateVisual();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        _showFocusRing = false;
        Focus();
        _dragging = true;
        CaptureMouse();
        UpdateFromX(e.GetPosition(this).X);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging && IsEnabled) UpdateFromX(e.GetPosition(this).X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            InvalidateVisual();
        }
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _dragging = false;
        InvalidateVisual();
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        _hover = true;
        InvalidateVisual();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = false;
        InvalidateVisual();
        base.OnMouseLeave(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEnabled) { base.OnKeyDown(e); return; }
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            _showFocusRing = true;
            InvalidateVisual();
        }
        double page = Math.Max(Step, Math.Round((Maximum - Minimum) / 10));
        double delta = e.Key switch
        {
            Key.Left or Key.Down => -(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Math.Max(Step, 8) : Step),
            Key.Right or Key.Up => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Math.Max(Step, 8) : Step,
            Key.PageDown => -page,
            Key.PageUp => page,
            _ => 0,
        };
        if (e.Key == Key.Home) { SetValue(Minimum); e.Handled = true; }
        else if (e.Key == Key.End) { SetValue(Maximum); e.Handled = true; }
        else if (delta != 0) { SetValue(_value + delta); e.Handled = true; }
        base.OnKeyDown(e);
    }

    internal void SetValueFromAutomation(double value)
    {
        if (IsEnabled) SetValue(value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SquircleSliderPeer(this);
}

/// <summary>滑块的屏幕阅读器桥接：对外暴露 Slider 语义与 RangeValuePattern。</summary>
internal sealed class SquircleSliderPeer : FrameworkElementAutomationPeer, IRangeValueProvider
{
    public SquircleSliderPeer(SquircleSlider owner) : base(owner) { }

    SquircleSlider Target => (SquircleSlider)base.Owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

    protected override string GetClassNameCore() => "SquircleSlider";

    protected override bool IsControlElementCore() => true;

    public double Value => Target.Value;

    public double Minimum => Target.Minimum;

    public double Maximum => Target.Maximum;

    public double SmallChange => Target.Step;

    public double LargeChange => Math.Max(Target.Step, 8);

    public bool IsReadOnly => !Target.IsEnabled;

    internal void NotifyValue(double oldValue, double newValue) =>
        RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, oldValue, newValue);

    public void SetValue(double value)
    {
        if (!Target.IsEnabled) throw new ElementNotEnabledException();
        Dispatcher.BeginInvoke(new Action(() => Target.SetValueFromAutomation(value)));
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);
}

/// <summary>自绘深色下拉框：圆角卡片和每一行都用 Squircle，替代白底的系统 ComboBox。</summary>
internal sealed class SquircleCombo : Grid
{
    const double ShadowMargin = 10;
    readonly UiTheme _theme;
    readonly SquircleSurface _focusRing;
    readonly SquircleSurface _box;
    readonly TextBlock _value;
    readonly TextBlock _chevron;
    readonly RotateTransform _chevronRotation = new();
    readonly Popup _popup;
    readonly SquircleSurface _panel;
    readonly StackPanel _rows = new();
    readonly List<SquircleSurface> _rowViews = [];
    readonly List<TextBlock> _rowChecks = [];
    readonly List<string> _items = [];
    ScrollViewer? _scrollHost;
    int _selected = -1;
    int _highlight = -1;
    bool _showFocusRing;
    long _lastClosedTick;

    public event EventHandler? SelectionChanged;

    public SquircleCombo(UiTheme theme, double width = 220)
    {
        _theme = theme;
        Width = width;
        HorizontalAlignment = HorizontalAlignment.Right;
        Height = 32;
        Focusable = true;

        _value = new TextBlock
        {
            Foreground = theme.Text,
            FontFamily = Typo.Ui,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Typo.Crisp(_value);
        _chevron = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = Typo.Icons,
            FontSize = 10,
            Foreground = theme.Muted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _chevronRotation,
        };
        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.Children.Add(_value);
        Grid.SetColumn(_chevron, 1);
        inner.Children.Add(_chevron);

        _focusRing = new SquircleSurface
        {
            Radius = 11,
            BorderBrush = theme.Accent,
            BorderThickness = new Thickness(2),
            Margin = new Thickness(-3),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _box = new SquircleSurface
        {
            Background = theme.Field,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 8,
            Padding = new Thickness(12, 0, 10, 0),
            Child = inner,
        };
        _box.MouseEnter += (_, _) => { if (IsEnabled) _box.Background = theme.FieldHover; };
        _box.MouseLeave += (_, _) => _box.Background = theme.Field;

        // 弹出面板用独立的同心 squircle 阴影层，不再用 DropShadowEffect（Effect 会被弹出窗口矩形裁成直角边）。
        _panel = new SquircleSurface
        {
            Background = theme.Card,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 12,
            Padding = new Thickness(4),
            Margin = new Thickness(ShadowMargin),
            Child = new SquircleScrollViewer(_rows, theme) { MaxHeight = 272, VerticalAlignment = VerticalAlignment.Top },
        };
        var panelHost = new Grid();
        panelHost.Children.Add(new SquircleShadow(ShadowMargin, 12, 7, 3, theme.IsDark ? 0.55 : 0.24));
        panelHost.Children.Add(_panel);
        _popup = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = false,
            Placement = PlacementMode.Custom,
            PlacementTarget = _box,
            CustomPopupPlacementCallback = PlacePopup,
            PopupAnimation = PopupAnimation.None,
            Child = panelHost,
        };
        _popup.Opened += (_, _) =>
        {
            AnimateChevron(180);
            (UIElementAutomationPeer.FromElement(this) as SquircleComboPeer)?.NotifyExpanded(true);
        };
        _popup.Closed += (_, _) =>
        {
            _lastClosedTick = Environment.TickCount64;
            _highlight = _selected;
            RefreshRows();
            AnimateChevron(0);
            (UIElementAutomationPeer.FromElement(this) as SquircleComboPeer)?.NotifyExpanded(false);
        };
        _box.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsEnabled) return;
            e.Handled = true;
            Focus();
            if (_popup.IsOpen) { _popup.IsOpen = false; return; }
            // StaysOpen=false 时点击展开着的下拉框本身：弹层先被鼠标按下关掉，松手又落在框上；
            // 这个时间窗内不要再把它重新打开。
            if (Environment.TickCount64 - _lastClosedTick < 250) return;
            OpenDropDown();
        };
        SizeChanged += (_, _) =>
        {
            if (ActualWidth > 0) _panel.MinWidth = ActualWidth;
            UpdateToolTip();
        };
        Loaded += (_, _) =>
        {
            _scrollHost = FindAncestorScrollViewer(this);
            if (_scrollHost is not null) _scrollHost.ScrollChanged += OnScrollHostChanged;
        };
        Unloaded += (_, _) =>
        {
            if (_scrollHost is not null) _scrollHost.ScrollChanged -= OnScrollHostChanged;
            _scrollHost = null;
        };
        Children.Add(_focusRing);
        Children.Add(_box);
        IsEnabledChanged += (_, _) => { if (!IsEnabled) _popup.IsOpen = false; };
    }

    static ScrollViewer? FindAncestorScrollViewer(DependencyObject start)
    {
        var current = VisualTreeHelper.GetParent(start);
        while (current is not null)
        {
            if (current is ScrollViewer viewer) return viewer;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    void OnScrollHostChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_popup.IsOpen && (Math.Abs(e.VerticalChange) > 0.01 || Math.Abs(e.HorizontalChange) > 0.01)) _popup.IsOpen = false;
    }

    CustomPopupPlacement[] PlacePopup(Size popupSize, Size targetSize, Point offset)
    {
        // 弹层在窗口内放不下时向上翻，保证不会顶出窗口底边。
        double belowY = targetSize.Height + 4 - ShadowMargin;
        double aboveY = -popupSize.Height + ShadowMargin - 4;
        var win = Window.GetWindow(this);
        bool placeAbove = false;
        if (win is not null && ActualHeight > 0)
        {
            double bottomInWindow = TranslatePoint(new Point(0, ActualHeight), win).Y;
            double spaceBelow = win.ActualHeight - bottomInWindow - 4;
            double needed = popupSize.Height - ShadowMargin;
            double spaceAbove = bottomInWindow - ActualHeight - 4;
            placeAbove = spaceBelow < needed && spaceAbove > spaceBelow;
        }
        return [new CustomPopupPlacement(new Point(-ShadowMargin, placeAbove ? aboveY : belowY), PopupPrimaryAxis.Horizontal)];
    }

    void AnimateChevron(double angle)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            _chevronRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            _chevronRotation.Angle = angle;
            return;
        }
        var animation = new DoubleAnimation(angle, TimeSpan.FromMilliseconds(90))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        _chevronRotation.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    void UpdateToolTip()
    {
        string text = _value.Text;
        double available = _value.ActualWidth;
        if (string.IsNullOrEmpty(text) || available <= 0) { _box.ToolTip = null; return; }
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(_value.FontFamily, _value.FontStyle, _value.FontWeight, _value.FontStretch), _value.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        _box.ToolTip = formatted.WidthIncludingTrailingWhitespace > available + 0.5 ? text : null;
    }

    public bool IsDropDownOpen => _popup.IsOpen;

    public string SelectedText => _selected >= 0 && _selected < _items.Count ? _items[_selected] : "";

    public void OpenDropDown()
    {
        if (!IsEnabled || _items.Count == 0) return;
        _highlight = _selected < 0 ? 0 : _selected;
        RefreshRows();
        _popup.IsOpen = true;
    }

    public void CloseDropDown() => _popup.IsOpen = false;

    void UpdateFocusVisual()
    {
        _focusRing.Visibility = _showFocusRing && IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
    }

    void MoveHighlight(int delta)
    {
        if (_items.Count == 0) return;
        int current = _highlight < 0 ? 0 : _highlight;
        _highlight = Math.Clamp(current + delta, 0, _items.Count - 1);
        RefreshRows();
    }

    void CommitHighlight()
    {
        int index = _highlight;
        _popup.IsOpen = false;
        if (index >= 0) SelectedIndex = index;
    }

    void MoveClosedSelection(int delta)
    {
        if (_items.Count == 0) return;
        int current = _selected < 0 ? 0 : _selected;
        SelectedIndex = Math.Clamp(current + delta, 0, _items.Count - 1);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (IsEnabled) Focus();
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = Keyboard.IsKeyDown(Key.Tab);
        UpdateFocusVisual();
        base.OnGotKeyboardFocus(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = false;
        UpdateFocusVisual();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Tab 移走焦点时取消未提交的高亮并收起面板（Tab 导航可能在 KeyDown 之前就被处理，所以放在 Preview 里）。
        if (e.Key == Key.Tab && _popup.IsOpen) _popup.IsOpen = false;
        base.OnPreviewKeyDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEnabled) { base.OnKeyDown(e); return; }
        if (e.Key is Key.Enter or Key.Space or Key.Down or Key.Up or Key.Home or Key.End or Key.Escape)
        {
            _showFocusRing = true;
            UpdateFocusVisual();
        }
        bool open = _popup.IsOpen;
        switch (e.Key)
        {
            case Key.Enter:
            case Key.Space:
                if (open) CommitHighlight();
                else OpenDropDown();
                e.Handled = true;
                break;
            case Key.Down:
                if (open) MoveHighlight(1);
                else OpenDropDown();
                e.Handled = true;
                break;
            case Key.Up:
                if (open) MoveHighlight(-1);
                else MoveClosedSelection(-1);
                e.Handled = true;
                break;
            case Key.Home:
                if (open) { _highlight = 0; RefreshRows(); }
                e.Handled = true;
                break;
            case Key.End:
                if (open && _items.Count > 0) { _highlight = _items.Count - 1; RefreshRows(); }
                e.Handled = true;
                break;
            case Key.Escape:
                if (open) { _popup.IsOpen = false; e.Handled = true; }
                break;
        }
        base.OnKeyDown(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SquircleComboPeer(this);

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            if (value < -1 || value >= _items.Count)
            {
                if (value == -1) SetSelected(-1);
                return;
            }
            SetSelected(value);
        }
    }

    public void SetItems(IReadOnlyList<string> items, int selectedIndex)
    {
        _items.Clear();
        _items.AddRange(items);
        _rows.Children.Clear();
        _rowViews.Clear();
        _rowChecks.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            var label = new TextBlock
            {
                Text = items[i],
                Foreground = _theme.Text,
                FontFamily = Typo.Ui,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Typo.Crisp(label);
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = Typo.Icons,
                FontSize = 11,
                Foreground = _theme.HighContrast ? _theme.Text : _theme.Accent,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 0, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            var rowInner = new Grid();
            rowInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowInner.Children.Add(label);
            Grid.SetColumn(check, 1);
            rowInner.Children.Add(check);
            var row = new SquircleSurface
            {
                Child = rowInner,
                Radius = 8,
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 1, 0, 1),
                Background = Brushes.Transparent,
                MinWidth = 160,
            };
            row.MouseEnter += (_, _) =>
            {
                _highlight = index;
                RefreshRows();
            };
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _highlight = index;
                _popup.IsOpen = false;
                SelectedIndex = index;
            };
            _rows.Children.Add(row);
            _rowViews.Add(row);
            _rowChecks.Add(check);
        }
        SetSelected(Math.Clamp(selectedIndex, -1, _items.Count - 1), notify: false);
    }

    void SetSelected(int index, bool notify = true)
    {
        if (index < -1 || index >= _items.Count) return;
        if (_selected == index) { RefreshRows(); return; }
        string oldText = _value.Text;
        _selected = index;
        _value.Text = index >= 0 ? _items[index] : "";
        _highlight = _selected;
        RefreshRows();
        UpdateToolTip();
        if (notify)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            (UIElementAutomationPeer.FromElement(this) as SquircleComboPeer)?.NotifySelection(oldText, _value.Text);
        }
    }

    void RefreshRows()
    {
        int active = _popup.IsOpen ? _highlight : _selected;
        for (int i = 0; i < _rowViews.Count; i++)
        {
            bool on = i == active;
            _rowViews[i].Background = on ? _theme.AccentSoft : Brushes.Transparent;
            _rowChecks[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

/// <summary>下拉框的屏幕阅读器桥接：暴露 ComboBox 语义、ExpandCollapsePattern 与当前值。</summary>
internal sealed class SquircleComboPeer : FrameworkElementAutomationPeer, IExpandCollapseProvider, IValueProvider
{
    public SquircleComboPeer(SquircleCombo owner) : base(owner) { }

    SquircleCombo Target => (SquircleCombo)base.Owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ComboBox;

    protected override string GetClassNameCore() => "SquircleCombo";

    protected override bool IsControlElementCore() => true;

    public ExpandCollapseState ExpandCollapseState =>
        Target.IsDropDownOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

    public void Expand()
    {
        if (!Target.IsEnabled) throw new ElementNotEnabledException();
        Dispatcher.BeginInvoke(new Action(Target.OpenDropDown));
    }

    public void Collapse() => Dispatcher.BeginInvoke(new Action(Target.CloseDropDown));

    public string Value => Target.SelectedText;

    public bool IsReadOnly => true;

    public void SetValue(string value) { }

    internal void NotifySelection(string oldValue, string newValue) =>
        RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, oldValue, newValue);

    internal void NotifyExpanded(bool expanded) =>
        RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
            expanded ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded,
            expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);

    public override object? GetPattern(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.ExpandCollapse => this,
        PatternInterface.Value => this,
        _ => base.GetPattern(patternInterface),
    };
}

/// <summary>
/// 可点击的自绘按钮/行：鼠标点击、键盘 Enter/Space、Tab 焦点环、UIA InvokePattern 全部支持。
/// 悬停底色由 <see cref="NormalBackground"/> / <see cref="HoverBackground"/> 驱动（留空则保持调用方设置的 Background）。
/// </summary>
internal sealed class SquircleButton : SquircleSurface
{
    readonly UiTheme _theme;
    bool _pressed;
    bool _showFocusRing;

    public event EventHandler? Click;

    public SquircleButton(UiTheme theme)
    {
        _theme = theme;
        Focusable = true;
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled && NormalBackground is not null) Background = NormalBackground;
        };
    }

    public Brush? NormalBackground { get; set; }
    public Brush? HoverBackground { get; set; }
    public Brush? PressedBackground { get; set; }
    /// <summary>标题栏关闭按钮用：吞掉 MouseDown，避免触发父级 DragMove。</summary>
    public bool SwallowMouseDown { get; set; }
    /// <summary>键盘焦点环颜色；强调色填充的按钮用 <see cref="UiTheme.FocusRing"/>，普通行默认 Accent。</summary>
    public Brush? FocusRingBrush { get; set; }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        if (HoverBackground is not null && IsEnabled) Background = HoverBackground;
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (NormalBackground is not null) Background = NormalBackground;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (SwallowMouseDown) e.Handled = true;
        if (IsEnabled)
        {
            Focus();
            _pressed = true;
            CaptureMouse();
            if (PressedBackground is not null) Background = PressedBackground;
        }
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (NormalBackground is not null)
            Background = IsMouseOver && HoverBackground is not null ? HoverBackground : NormalBackground;
        bool invoke = _pressed && IsEnabled && IsMouseOver;
        _pressed = false;
        ReleaseMouseCapture();
        if (invoke)
        {
            e.Handled = true;
            Invoke();
        }
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _pressed = false;
        if (NormalBackground is not null)
            Background = IsMouseOver && HoverBackground is not null ? HoverBackground : NormalBackground;
        base.OnLostMouseCapture(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsEnabled && e.Key is Key.Enter or Key.Space)
        {
            if (e.IsRepeat) { e.Handled = true; return; }   // 按住不放不回连续触发
            _showFocusRing = true;
            InvalidateVisual();
            e.Handled = true;
            Invoke();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = Keyboard.IsKeyDown(Key.Tab);
        InvalidateVisual();
        base.OnGotKeyboardFocus(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        _showFocusRing = false;
        InvalidateVisual();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!IsKeyboardFocused || !_showFocusRing) return;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 || h <= 2) return;
        var pen = new Pen(FocusRingBrush ?? _theme.Accent, 2) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        var ring = new Rect(1, 1, w - 2, h - 2);
        dc.DrawGeometry(null, pen, Squircle.Create(ring, Math.Max(0, Radius - 1)));
    }

    internal void Invoke()
    {
        if (IsEnabled) Click?.Invoke(this, EventArgs.Empty);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SquircleButtonPeer(this);
}

/// <summary>按钮的屏幕阅读器桥接：暴露 Button 语义与 InvokePattern。</summary>
internal sealed class SquircleButtonPeer : FrameworkElementAutomationPeer, IInvokeProvider
{
    public SquircleButtonPeer(SquircleButton owner) : base(owner) { }

    SquircleButton Target => (SquircleButton)base.Owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

    protected override string GetClassNameCore() => "SquircleButton";

    protected override bool IsControlElementCore() => true;

    public void Invoke()
    {
        if (!Target.IsEnabled) throw new ElementNotEnabledException();
        Dispatcher.BeginInvoke(new Action(Target.Invoke));
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);
}

/// <summary>
/// 同心 squircle 阴影层：沿板沿向外画 20 条细描边，alpha 由板沿向外按 (1-t)^2 衰减。
/// 阴影范围（extent + drop）必须小于四周留白（plateMargin），否则会被窗口/弹出层矩形裁成直角暗边。
/// </summary>
internal sealed class SquircleShadow : FrameworkElement
{
    const int Steps = 20;
    readonly double _plateMargin, _radius, _extent, _drop;
    readonly Pen[] _pens;

    public SquircleShadow(double plateMargin, double plateRadius, double extent, double drop, double peak)
    {
        _plateMargin = plateMargin;
        _radius = plateRadius;
        _extent = extent;
        _drop = drop;
        IsHitTestVisible = false;
        double step = extent / Steps;
        _pens = new Pen[Steps];
        for (int k = 0; k < Steps; k++)
        {
            double t = (k + 0.5) / Steps;
            byte alpha = (byte)Math.Round(255 * Math.Clamp(peak, 0, 1) * (1 - t) * (1 - t));
            var brush = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
            brush.Freeze();
            var pen = new Pen(brush, step) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            _pens[k] = pen;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - _plateMargin * 2, h = ActualHeight - _plateMargin * 2;
        if (w <= 0 || h <= 0) return;
        var plate = new Rect(_plateMargin, _plateMargin + _drop, w, h);
        double step = _extent / Steps;
        for (int k = 0; k < Steps; k++)
        {
            double d = (k + 0.5) * step;
            var layer = new Rect(plate.X - d, plate.Y - d, plate.Width + d * 2, plate.Height + d * 2);
            dc.DrawGeometry(null, _pens[k], Squircle.Create(layer, Math.Max(0, _radius + d)));
        }
    }
}

/// <summary>
/// 带细滚动条的 ScrollViewer：隐藏系统浅灰滚动条，右侧用 <see cref="SquircleSurface"/> 自绘 8px 细条
/// （所有圆角统一用 Squircle 算法），支持拖动和滚轮。
/// </summary>
internal sealed class SquircleScrollViewer : Grid
{
    readonly ScrollViewer _view;
    readonly SquircleSurface _thumb;
    readonly TranslateTransform _thumbShift = new();
    bool _dragging;
    double _grabOffset;

    public SquircleScrollViewer(UIElement content, UiTheme theme)
    {
        _view = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = content,
        };
        Children.Add(_view);
        _thumb = new SquircleSurface
        {
            Width = 8,
            Radius = 4,
            Background = theme.TrackOff,
            Opacity = ThumbOpacity,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, TopPad, 5, BottomPad),
            Visibility = Visibility.Collapsed,
            RenderTransform = _thumbShift,
        };
        Children.Add(_thumb);
        _view.ScrollChanged += (_, _) => UpdateThumb();
        SizeChanged += (_, _) => UpdateThumb();
        MouseEnter += (_, _) => { if (_thumb.Visibility == Visibility.Visible) _thumb.Opacity = 0.8; };
        MouseLeave += (_, _) => { if (!_dragging) _thumb.Opacity = ThumbOpacity; };
        _thumb.MouseEnter += (_, _) => _thumb.Opacity = 0.85;
        _thumb.MouseLeave += (_, _) => { if (!_dragging) _thumb.Opacity = ThumbOpacity; };
        _thumb.MouseLeftButtonDown += (_, e) =>
        {
            _dragging = true;
            _grabOffset = e.GetPosition(this).Y - _thumbShift.Y - TopPad;
            _thumb.CaptureMouse();
            _thumb.Opacity = 0.95;
            e.Handled = true;
        };
        _thumb.MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            double track = TrackHeight;
            double thumbH = _thumb.Height;
            double y = Math.Clamp(e.GetPosition(this).Y - _grabOffset - TopPad, 0, Math.Max(0, track - thumbH));
            double range = Math.Max(0, track - thumbH);
            if (range > 0 && _view.ScrollableHeight > 0) _view.ScrollToVerticalOffset(y / range * _view.ScrollableHeight);
            e.Handled = true;
        };
        _thumb.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false;
            _thumb.ReleaseMouseCapture();
            _thumb.Opacity = _thumb.IsMouseOver ? 0.85 : ThumbOpacity;
            e.Handled = true;
        };
        _thumb.LostMouseCapture += (_, _) => { _dragging = false; _thumb.Opacity = ThumbOpacity; };
    }

    const double TopPad = 6, BottomPad = 14, ThumbOpacity = 0.5;

    double TrackHeight => Math.Max(0, ActualHeight - TopPad - BottomPad);

    public double VerticalOffset
    {
        get => _view.VerticalOffset;
        set => _view.ScrollToVerticalOffset(value);
    }

    void UpdateThumb()
    {
        double viewport = _view.ViewportHeight;
        double extent = _view.ExtentHeight;
        double track = TrackHeight;
        if (extent <= viewport + 0.5 || track <= 0)
        {
            _thumb.Visibility = Visibility.Collapsed;
            _thumbShift.Y = 0;
            return;
        }
        double h = Math.Max(28, track * viewport / extent);
        h = Math.Min(h, track);
        _thumb.Height = h;
        double range = Math.Max(0, track - h);
        double offset = _view.ScrollableHeight > 0 ? _view.VerticalOffset / _view.ScrollableHeight : 0;
        _thumbShift.Y = range * Math.Clamp(offset, 0, 1);
        _thumb.Visibility = Visibility.Visible;
    }
}

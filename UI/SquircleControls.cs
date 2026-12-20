using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>设置页与自绘控件的调色板（深/浅主题一套；圆角一律走 <see cref="Squircle"/>）。</summary>
internal sealed class UiTheme
{
    public bool Dark { get; }
    public Brush Window { get; }
    public Brush Card { get; }
    public Brush Field { get; }
    public Brush FieldHover { get; }
    public Brush Border { get; }
    public Brush Divider { get; }
    public Brush Text { get; }
    public Brush Muted { get; }
    public Brush Accent { get; }
    public Brush AccentSoft { get; }
    public Brush TrackOff { get; }
    public Brush Thumb { get; }
    public Brush RowHover { get; }
    public Brush CloseHover { get; }
    public bool IsDark => Dark;

    public UiTheme(bool dark)
    {
        Dark = dark;
        Window = Solid(dark ? 0xFF1A1A1D : 0xFFF3F3F6);
        Card = Solid(dark ? 0xFF242428 : 0xFFFFFFFF);
        Field = Solid(dark ? 0xFF2D2D32 : 0xFFEDEDF2);
        FieldHover = Solid(dark ? 0xFF37373E : 0xFFE3E3EA);
        Border = Solid(dark ? 0xFF3A3A42 : 0xFFD8D8DF);
        Divider = Solid(dark ? 0xFF303037 : 0xFFE2E2E8);
        Text = Solid(dark ? 0xFFF4F4F6 : 0xFF1D1D20);
        Muted = Solid(dark ? 0xFFAEAEB8 : 0xFF5E5E68);
        Accent = Solid(dark ? 0xFF8A78F6 : 0xFF6B58E8);
        AccentSoft = Solid(dark ? 0x358A78F6 : 0x246B58E8);
        TrackOff = Solid(dark ? 0xFF4A4A53 : 0xFFC9C9D2);
        Thumb = Solid(dark ? 0xFFFFFFFF : 0xFFFFFFFF);
        RowHover = Solid(dark ? 0x24FFFFFF : 0x12000000);
        CloseHover = Solid(dark ? 0xFF3A3A42 : 0xFFDEDEE5);
    }

    static Brush Solid(long argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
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

    public event EventHandler? Changed;

    public SquircleToggle(UiTheme theme, bool isChecked = false)
    {
        _theme = theme;
        _checked = isChecked;
        Width = 44;
        Height = 24;
        Focusable = true;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        Knob = isChecked ? 1 : 0;
        MouseLeftButtonUp += (_, e) =>
        {
            if (!IsEnabled) return;
            e.Handled = true;
            Toggle();
        };
        MouseEnter += (_, _) => { _hover = true; InvalidateVisual(); };
        MouseLeave += (_, _) => { _hover = false; InvalidateVisual(); };
        IsEnabledChanged += (_, _) =>
        {
            Opacity = IsEnabled ? 1 : 0.4;
            Cursor = IsEnabled ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        };
    }

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Animate(value ? 1 : 0);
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
        if (!IsLoaded) { Knob = target; return; }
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
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            Toggle();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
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
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        IsEnabledChanged += (_, _) =>
        {
            Opacity = IsEnabled ? 1 : 0.38;
            Cursor = IsEnabled ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        };
    }

    public double Value
    {
        get => _value;
        set => SetValue(value, notify: false);
    }

    public void SetValue(double value, bool notify = true)
    {
        double clamped = Math.Clamp(value, Minimum, Maximum);
        if (Step > 0) clamped = Math.Round((clamped - Minimum) / Step) * Step + Minimum;
        clamped = Math.Clamp(clamped, Minimum, Maximum);
        if (Math.Abs(clamped - _value) < 1e-9) return;
        _value = clamped;
        InvalidateVisual();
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
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
        {
            _showFocusRing = true;
            InvalidateVisual();
        }
        double delta = e.Key switch
        {
            Key.Left or Key.Down => -(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Math.Max(Step, 8) : Step),
            Key.Right or Key.Up => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Math.Max(Step, 8) : Step,
            _ => 0,
        };
        if (e.Key == Key.Home) { SetValue(Minimum); e.Handled = true; }
        else if (e.Key == Key.End) { SetValue(Maximum); e.Handled = true; }
        else if (delta != 0) { SetValue(_value + delta); e.Handled = true; }
        base.OnKeyDown(e);
    }
}

/// <summary>自绘深色下拉框：圆角卡片和每一行都用 Squircle，替代白底的系统 ComboBox。</summary>
internal sealed class SquircleCombo : Grid
{
    readonly UiTheme _theme;
    readonly SquircleSurface _box;
    readonly TextBlock _value;
    readonly Popup _popup;
    readonly SquircleSurface _panel;
    readonly StackPanel _rows = new();
    readonly List<SquircleSurface> _rowViews = [];
    readonly List<string> _items = [];
    int _selected = -1;

    public event EventHandler? SelectionChanged;

    public SquircleCombo(UiTheme theme, double width = 210)
    {
        _theme = theme;
        Width = width;
        HorizontalAlignment = HorizontalAlignment.Right;
        Height = 34;

        _value = new TextBlock
        {
            Foreground = theme.Text,
            FontFamily = Typo.Ui,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Typo.Crisp(_value);
        var chevron = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = Typo.Icons,
            FontSize = 10,
            Foreground = theme.Muted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.Children.Add(_value);
        Grid.SetColumn(chevron, 1);
        inner.Children.Add(chevron);

        _box = new SquircleSurface
        {
            Background = theme.Field,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 10,
            Padding = new Thickness(12, 0, 10, 0),
            Child = inner,
            Cursor = Cursors.Hand,
        };
        _box.MouseEnter += (_, _) => { if (IsEnabled) _box.Background = theme.FieldHover; };
        _box.MouseLeave += (_, _) => _box.Background = theme.Field;

        _panel = new SquircleSurface
        {
            Background = theme.Card,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 12,
            Padding = new Thickness(4),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = theme.IsDark ? 0.45 : 0.22, Color = Colors.Black },
            Child = _rows,
        };
        _popup = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = false,
            Placement = PlacementMode.Bottom,
            PlacementTarget = _box,
            VerticalOffset = 4,
            PopupAnimation = PopupAnimation.None,
            Child = _panel,
        };
        _box.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsEnabled) return;
            e.Handled = true;
            _popup.IsOpen = !_popup.IsOpen;
        };
        SizeChanged += (_, _) => { if (ActualWidth > 0) _panel.MinWidth = ActualWidth; };
        Children.Add(_box);
        IsEnabledChanged += (_, _) =>
        {
            Opacity = IsEnabled ? 1 : 0.4;
            _box.Cursor = IsEnabled ? Cursors.Hand : Cursors.Arrow;
        };
    }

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
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            var label = new TextBlock
            {
                Text = items[i],
                Foreground = _theme.Text,
                FontFamily = Typo.Ui,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Typo.Crisp(label);
            var row = new SquircleSurface
            {
                Child = label,
                Radius = 7,
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 1, 0, 1),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };
            row.MouseEnter += (_, _) => { if (index != _selected) row.Background = _theme.RowHover; };
            row.MouseLeave += (_, _) => { if (index != _selected) row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _popup.IsOpen = false;
                SelectedIndex = index;
            };
            _rows.Children.Add(row);
            _rowViews.Add(row);
        }
        SetSelected(Math.Clamp(selectedIndex, -1, _items.Count - 1), notify: false);
    }

    void SetSelected(int index, bool notify = true)
    {
        if (index < -1 || index >= _items.Count) return;
        if (_selected == index) { RefreshRows(); return; }
        _selected = index;
        _value.Text = index >= 0 ? _items[index] : "";
        RefreshRows();
        if (notify) SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    void RefreshRows()
    {
        for (int i = 0; i < _rowViews.Count; i++)
        {
            bool selected = i == _selected;
            _rowViews[i].Background = selected ? _theme.AccentSoft : Brushes.Transparent;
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
    readonly UiTheme _theme;
    bool _dragging;
    double _grabOffset;

    public SquircleScrollViewer(UIElement content, UiTheme theme)
    {
        _theme = theme;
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
            Width = 6,
            Radius = 3,
            Background = theme.TrackOff,
            Opacity = 0.34,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 5, 6),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            RenderTransform = _thumbShift,
        };
        Children.Add(_thumb);
        _view.ScrollChanged += (_, _) => UpdateThumb();
        SizeChanged += (_, _) => UpdateThumb();
        MouseEnter += (_, _) => { if (_thumb.Visibility == Visibility.Visible) _thumb.Opacity = 0.8; };
        MouseLeave += (_, _) => { if (!_dragging) _thumb.Opacity = 0.34; };
        _thumb.MouseEnter += (_, _) => _thumb.Opacity = 0.85;
        _thumb.MouseLeave += (_, _) => { if (!_dragging) _thumb.Opacity = 0.34; };
        _thumb.MouseLeftButtonDown += (_, e) =>
        {
            _dragging = true;
            _grabOffset = e.GetPosition(this).Y - _thumbShift.Y - 6;
            _thumb.CaptureMouse();
            _thumb.Opacity = 0.95;
            e.Handled = true;
        };
        _thumb.MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            double track = Math.Max(0, ActualHeight - 12);
            double thumbH = _thumb.Height;
            double y = Math.Clamp(e.GetPosition(this).Y - _grabOffset - 6, 0, Math.Max(0, track - thumbH));
            double range = Math.Max(0, track - thumbH);
            if (range > 0 && _view.ScrollableHeight > 0) _view.ScrollToVerticalOffset(y / range * _view.ScrollableHeight);
            e.Handled = true;
        };
        _thumb.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false;
            _thumb.ReleaseMouseCapture();
            _thumb.Opacity = _thumb.IsMouseOver ? 0.85 : 0.34;
            e.Handled = true;
        };
        _thumb.LostMouseCapture += (_, _) => { _dragging = false; _thumb.Opacity = 0.34; };
    }

    void UpdateThumb()
    {
        double viewport = _view.ViewportHeight;
        double extent = _view.ExtentHeight;
        double track = Math.Max(0, ActualHeight - 12);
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

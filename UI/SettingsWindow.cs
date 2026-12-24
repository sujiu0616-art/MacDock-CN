using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// MacDock 设置窗口：单列分组列表（分组标题在容器外，白卡无描边，行间分隔线），
/// 所有圆角统一走 <see cref="Squircle"/>。改动在 40ms 防抖后应用（滑块拖动中 Dock 实时预览）；关闭时先落盘未应用的变化。
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    readonly DockSettings _settings;
    readonly Func<bool> _apply;
    readonly Action<bool> _setAutoStart;
    readonly Action _reopen;
    readonly Action _addApp;
    readonly Action _quit;
    readonly UiTheme _theme;
    readonly Brush _text, _subtle;
    readonly FontFamily _font = Typo.Ui;
    readonly DispatcherTimer _applyTimer;
    SquircleScrollViewer _scroll = null!;
    SquircleSurface _saveNoticeBox = null!;
    TextBlock _saveNotice = null!;
    SquircleCombo? _themeCombo, _languageCombo;
    static double _savedScrollOffset;
    static Rect? _savedBounds;
    static string? _pendingFocus;
    bool _loading = true;
    bool _pendingApply;

    public SettingsWindow(DockSettings settings, Func<bool> apply, bool autoStart, Action<bool> setAutoStart,
        Action reopen, Action addApp, Action quit)
    {
        _settings = settings;
        _apply = apply;
        _setAutoStart = setAutoStart;
        _reopen = reopen;
        _addApp = addApp;
        _quit = quit;
        bool dark = Theme.IsDark;
        _theme = new UiTheme(dark);
        _text = _theme.Text;
        _subtle = _theme.Muted;
        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _applyTimer.Tick += (_, _) => FlushApply();
        Closed += (_, _) =>
        {
            _savedScrollOffset = _scroll.VerticalOffset;
            if (WindowState == WindowState.Normal) _savedBounds = new Rect(Left, Top, Width, Height);
            // 正在下载更新时不取消：窗口关掉也让它下完并启动安装器；只是检查更新则取消。
            if (!_downloading) _updateCts?.Cancel();
            FlushApply();
        };

        Title = Loc.T("{0} Settings", AppInfo.Name);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 640;
        MinHeight = 480;
        var workArea = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (_savedBounds is Rect saved && saved.Width >= MinWidth && saved.Height >= MinHeight)
        {
            // 主题/语言切换会关窗重开：恢复上次的位置和尺寸，不跳回屏幕中央。
            Width = Math.Min(saved.Width, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
            Height = Math.Min(saved.Height, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(saved.Left, SystemParameters.VirtualScreenLeft - Width + 160,
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 160);
            Top = Math.Clamp(saved.Top, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80);
        }
        else
        {
            Width = Math.Min(760, Math.Max(MinWidth, workArea.Width * 0.72));
            Height = Math.Min(880, Math.Max(MinHeight, workArea.Height * 0.86));
        }
        FontFamily = _font;
        Foreground = _text;
        Typo.Crisp(this);
        Resources.Add(typeof(ToolTip), BuildToolTipStyle());

        var content = new StackPanel
        {
            Margin = new Thickness(28, 8, 28, 28),
            MaxWidth = 680,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        // ── 外观 ─────────────────────────────────────────────
        UIElement themeRow = BuildThemeRow();
        Grid ratioRow = null!;
        Grid iconRow = null!;
        ratioRow = BuildSliderRow(Loc.T("Magnification ratio"), Loc.T("How much an icon grows under the pointer"), 100, 200,
            Math.Clamp(Math.Round(_settings.MagnificationRatio * 100), 100, 200), "%",
            v =>
            {
                _settings.SetMagnificationRatio(v / 100.0);
                ScheduleApply();
            }, out var ratioSlider, out var ratioInput);
        iconRow = BuildSliderRow(Loc.T("Icon size"), Loc.T("Resting size of Dock icons"), 24, 96, _settings.IconSize, "px",
            v =>
            {
                double ratio = Math.Clamp(ratioSlider.Value / 100.0, DockSettings.MinMagnificationRatio, DockSettings.MaxMagnificationRatio);
                _settings.IconSize = Math.Round(v);
                _settings.SetMagnificationRatio(ratio);
                ratioSlider.SetValue(Math.Clamp(Math.Round(_settings.MagnificationRatio * 100), 100, 200), notify: false);
                ratioInput.Text = ((int)Math.Round(ratioSlider.Value)).ToString();
                ScheduleApply();
            }, out _, out _);

        Grid magnifyRow = BuildToggleRow(Loc.T("Magnify icons under the pointer"), null, _settings.Magnification, v =>
        {
            _settings.Magnification = v;
            SetRowEnabled(ratioRow, v);
        });
        SetRowEnabled(ratioRow, _settings.Magnification);

        var appearance = Section(Loc.T("Appearance"), themeRow, iconRow, magnifyRow, ratioRow);

        // ── 程序坞 ───────────────────────────────────────────
        Grid residentRow = null!, revealRow = null!, edgeGapRow = null!;
        FrameworkElement exitStyleRow = null!;
        residentRow = BuildToggleRow(Loc.T("Keep resident when a window is maximized"),
            Loc.T("When Auto Hide is off: keep the Dock visible while windows are maximized and reserve its space. Turn off to keep it visible only on the desktop."),
            _settings.ResidentOnMaximized, v =>
            {
                _settings.ResidentOnMaximized = v;
                RefreshDockRows();
            });
        revealRow = BuildToggleRow(Loc.T("Allow edge reveal while only on desktop"),
            Loc.T("Only applies to desktop-only mode: hovering the screen edge temporarily shows the Dock above windows without reserving space."),
            _settings.DesktopEdgeReveal, v => _settings.DesktopEdgeReveal = v);
        double initialGap = _settings.DesktopEdgeGap ?? Math.Max(0, Math.Round(_settings.IconSize * 0.09));
        edgeGapRow = BuildSliderRow(Loc.T("Distance from screen edge"),
            Loc.T("Distance between the Dock plate and the screen edge (with a same-edge taskbar: taskbar thickness + this distance)."),
            0, 40, initialGap, "px", v =>
            {
                _settings.DesktopEdgeGap = Math.Round(v);
                ScheduleApply();
            }, out _, out _);
        exitStyleRow = BuildDesktopExitStyleRow();
        void RefreshDockRows()
        {
            // 从属项统一置灰不隐藏：高度稳定，不把下方内容顶来顶去。
            bool auto = _settings.AutoHide;
            SetRowEnabled(residentRow, !auto);
            bool desktopOnly = !auto && !_settings.ResidentOnMaximized;
            SetRowEnabled(revealRow, desktopOnly);
            SetRowEnabled(exitStyleRow, desktopOnly);
        }
        var dockRows = new List<UIElement>
        {
            BuildDockPositionRow(),
            BuildToggleRow(Loc.T("Hide automatically"), Loc.T("Keep the Dock hidden until the pointer reaches the screen edge"),
                _settings.AutoHide, v =>
                {
                    _settings.AutoHide = v;
                    RefreshDockRows();
                }),
            residentRow,
            revealRow,
            edgeGapRow,
            exitStyleRow,
        };
        var displays = Displays.All();
        if (displays.Count > 1)
        {
            dockRows.Add(BuildDisplayRow(displays));
            dockRows.Add(BuildToggleRow(Loc.T("Follow the pointer to the top edge of another display"),
                Loc.T("Show the Dock on the display whose top edge the pointer reaches"),
                _settings.FollowPointer, v => _settings.FollowPointer = v));
        }
        RefreshDockRows();
        var dockSection = Section(Loc.T("Dock"), dockRows.ToArray());

        // ── 音乐灵动岛 ───────────────────────────────────────
        UIElement islandPositionRow = BuildIslandPositionRow();
        var islandToggle = BuildToggleRow(Loc.T("Show the music island while something is playing"),
            Loc.T("Show a compact now-playing island at the top while media is playing"),
            _settings.MusicIsland, v =>
            {
                _settings.MusicIsland = v;
                SetRowEnabled(islandPositionRow, v);
            });
        SetRowEnabled(islandPositionRow, _settings.MusicIsland);
        var islandSection = Section(Loc.T("Music island"), islandToggle, islandPositionRow);

        // ── 游戏 ─────────────────────────────────────────────
        string shortcut = _settings.GameModeHotkey.Replace("+", " + ");
        var gameModeRows = new UIElement[]
        {
            BuildToggleRow(Loc.T("Game Mode"),
                Loc.T("Suppress notification bouncing (and keep the Dock from lingering for notifications)") + "\n" + Loc.T("Shortcut: {0}", shortcut),
                _settings.GameMode, v => _settings.GameMode = v),
            BuildToggleRow(Loc.T("Turn Game Mode on while a full-screen app is in front"),
                Loc.T("Turns on automatically while a full-screen app or a game recognised by Game Bar is in front"),
                _settings.GameModeAuto, v => _settings.GameModeAuto = v),
        };
        var gameModeSection = Section(Loc.T("Gaming"), gameModeRows);

        // ── 系统 ─────────────────────────────────────────────
        var systemSection = Section(Loc.T("System"),
            BuildToggleRow(Loc.T("Start with Windows"),
                Loc.T("Launch {0} automatically when you sign in", AppInfo.Name), autoStart, v => _setAutoStart(v)),
            BuildLanguageRow(),
            ActionRow(Loc.T("Add app to Launchpad"), _addApp));

        content.Children.Add(appearance);
        content.Children.Add(dockSection);
        content.Children.Add(islandSection);
        content.Children.Add(gameModeSection);
        content.Children.Add(systemSection);
        content.Children.Add(AboutSection());

        var scroll = new SquircleScrollViewer(content, _theme);
        _scroll = scroll;

        // 阴影不再挂在 frame 的 DropShadowEffect 上：Effect 会把整棵内容树栅格化，且 BlurRadius 30 + Depth 7
        // 超过窗口四周 18 DIU 留白，被分层窗口矩形边界硬裁成直角暗边（圆角外出现直角阴影）。
        // 改成 frame 下面单独一层同心 squircle 阴影：范围 13 DIU + 下偏 4 DIU 严格落在 18 DIU 留白内，沿圆角曲线渐隐。
        var frame = new SquircleSurface
        {
            Background = _theme.Window,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 18,
            Margin = new Thickness(18),
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(BuildTitleBar());
        var divider = new Border { Height = 1, Background = _theme.Divider };
        Grid.SetRow(divider, 1);
        layout.Children.Add(divider);
        Grid.SetRow(scroll, 2);
        layout.Children.Add(scroll);

        // 保存失败提示：浮在滚动区底部，不随内容滚走，也不占布局高度。
        _saveNotice = new TextBlock
        {
            Text = Loc.T("Settings could not be saved. Check disk space or permissions."),
            FontFamily = _font,
            FontSize = 12,
            Foreground = _theme.Danger,
            TextWrapping = TextWrapping.Wrap,
        };
        Typo.Crisp(_saveNotice);
        AutomationProperties.SetLiveSetting(_saveNotice, AutomationLiveSetting.Polite);
        _saveNoticeBox = new SquircleSurface
        {
            Background = _theme.Card,
            BorderBrush = _theme.Danger,
            BorderThickness = new Thickness(1),
            Radius = 10,
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(28, 0, 28, 16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = _saveNotice,
        };
        Grid.SetRow(_saveNoticeBox, 2);
        layout.Children.Add(_saveNoticeBox);

        // 窗口按钮放在滚动内容之后：Tab 顺序先走设置项，最后才到最小化/关闭。
        var buttons = BuildWindowButtons();
        Grid.SetRow(buttons, 0);
        layout.Children.Add(buttons);

        AddResizeGrips(layout);
        frame.Child = layout;
        var root = new Grid();
        root.Children.Add(new SquircleShadow(18, 18, 13, 4, dark ? 0.72 : 0.30));
        root.Children.Add(frame);
        Content = root;

        // 主题/语言切换会关窗重开（_reopen）：恢复重开前的滚动位置与焦点，避免跳回顶部。
        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Math.Abs(_savedScrollOffset) > 0.5) _scroll.VerticalOffset = _savedScrollOffset;
            if (_pendingFocus == "theme") _themeCombo?.Focus();
            else if (_pendingFocus == "language") _languageCombo?.Focus();
            _pendingFocus = null;
        }), DispatcherPriority.Loaded);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            // 下拉面板打开或正在编辑数值框时，Escape 交给控件自己处理（收起面板 / 取消编辑），不直接关窗。
            if (Keyboard.FocusedElement is SquircleCombo { IsDropDownOpen: true }) return;
            if (Keyboard.FocusedElement is TextBox) return;
            e.Handled = true;
            Close();
        };
        _loading = false;
    }

    IntPtr _ownAppHandle;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _ownAppHandle = new WindowInteropHelper(this).Handle;
        WindowRules.RegisterOwnAppWindow(_ownAppHandle);
    }

    protected override void OnClosed(EventArgs e)
    {
        WindowRules.UnregisterOwnAppWindow(_ownAppHandle);
        _ownAppHandle = IntPtr.Zero;
        base.OnClosed(e);
    }

    /// <summary>“跟随系统”时 Windows 切换深浅色：Dock 刷新后通知设置窗重建，保留位置/滚动/焦点。</summary>
    internal void OnSystemThemeChanged()
    {
        if (_pendingFocus is not null) return; // 设置窗自己切换主题时已经安排了重开，避免连开两次
        if (_theme.IsDark == Theme.IsDark) return;
        _pendingFocus = "system";
        Dispatcher.BeginInvoke(new Action(_reopen), DispatcherPriority.Background);
    }

    Style BuildToolTipStyle()
    {
        var template = new ControlTemplate(typeof(ToolTip));
        var surface = new FrameworkElementFactory(typeof(SquircleSurface));
        surface.SetValue(SquircleSurface.BackgroundProperty, _theme.Card);
        surface.SetValue(SquircleSurface.BorderBrushProperty, _theme.Border);
        surface.SetValue(SquircleSurface.BorderThicknessProperty, new Thickness(1));
        surface.SetValue(SquircleSurface.RadiusProperty, 8.0);
        surface.SetValue(SquircleSurface.PaddingProperty, new Thickness(8, 5, 8, 5));
        surface.SetValue(MaxWidthProperty, 360.0);
        surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        template.VisualTree = surface;
        template.Seal();
        var style = new Style(typeof(ToolTip));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(Control.ForegroundProperty, _theme.Text));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, _font));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
        style.Setters.Add(new Setter(ToolTipService.HasDropShadowProperty, false));
        style.Seal();
        return style;
    }

    // ── 标题栏 / 窗口按钮 ─────────────────────────────────────

    UIElement BuildTitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent, Height = 56 };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        var title = new TextBlock
        {
            Text = Loc.T("Settings"),
            FontFamily = _font,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = _theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 0, 0),
        };
        Typo.Crisp(title);
        bar.Children.Add(title);
        return bar;
    }

    UIElement BuildWindowButtons()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 10, 0),
        };

        var minGlyph = new TextBlock
        {
            Text = "\uE921",
            FontFamily = Typo.Icons,
            FontSize = 11,
            Foreground = _theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var minimize = new SquircleButton(_theme)
        {
            Width = 32,
            Height = 32,
            Radius = 16,
            Background = Brushes.Transparent,
            NormalBackground = Brushes.Transparent,
            HoverBackground = _theme.CloseHover,
            PressedBackground = _theme.Border,
            Margin = new Thickness(0, 0, 4, 0),
            Child = minGlyph,
        };
        AutomationProperties.SetName(minimize, Loc.T("Minimize"));
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        panel.Children.Add(minimize);

        var closeGlyph = new TextBlock
        {
            Text = "\uE8BB",
            FontFamily = Typo.Icons,
            FontSize = 11,
            Foreground = _theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new SquircleButton(_theme)
        {
            Width = 32,
            Height = 32,
            Radius = 16,
            Background = Brushes.Transparent,
            NormalBackground = Brushes.Transparent,
            HoverBackground = _theme.CloseHover,
            PressedBackground = _theme.Border,
            // 必须拦住 MouseDown：标题栏的 DragMove 挂在冒泡上，不拦的话点叉会进入拖动、吞掉 MouseUp。
            SwallowMouseDown = true,
            Child = closeGlyph,
        };
        AutomationProperties.SetName(close, Loc.T("Close"));
        close.Click += (_, _) => Close();
        panel.Children.Add(close);
        return panel;
    }

    // ── 分组与行 ─────────────────────────────────────────────

    FrameworkElement Section(string heading, params UIElement[] rows)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };
        var head = new TextBlock
        {
            Text = heading,
            FontFamily = _font,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = _subtle,
            Margin = new Thickness(4, 0, 0, 8),
        };
        Typo.Crisp(head);
        group.Children.Add(head);
        var body = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            body.Children.Add(rows[i]);
            if (i < rows.Length - 1)
            {
                body.Children.Add(new Border
                {
                    Height = 1,
                    Background = _theme.Divider,
                    Margin = new Thickness(16, 0, 16, 0),
                });
            }
        }
        group.Children.Add(new SquircleSurface { Background = _theme.Card, Radius = 14, Child = body });
        return group;
    }

    static void SetRowEnabled(UIElement row, bool enabled)
    {
        row.IsEnabled = enabled;
        row.Opacity = enabled ? 1 : 0.45;
    }

    static StackPanel LabelStack(string title, string? description, FontFamily font, Brush text, Brush muted, double titleSize = 14)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock
        {
            Text = title,
            FontFamily = font,
            FontSize = titleSize,
            Foreground = text,
            TextWrapping = TextWrapping.Wrap,
        };
        Typo.Crisp(label);
        stack.Children.Add(label);
        if (!string.IsNullOrWhiteSpace(description))
        {
            var desc = new TextBlock
            {
                Text = description,
                FontFamily = font,
                FontSize = 12,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
                LineHeight = 17,
            };
            Typo.Crisp(desc);
            stack.Children.Add(desc);
        }
        return stack;
    }

    static Grid ControlRow(StackPanel left, FrameworkElement control, double minHeight = 56)
    {
        var grid = new Grid { MinHeight = minHeight, Margin = new Thickness(16, 0, 16, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(left);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    Grid BuildToggleRow(string title, string? description, bool value, Action<bool> set)
    {
        var left = LabelStack(title, description, _font, _text, _subtle);
        var toggle = new SquircleToggle(_theme, value);
        AutomationProperties.SetName(toggle, title);
        if (!string.IsNullOrWhiteSpace(description)) AutomationProperties.SetHelpText(toggle, description);
        toggle.Changed += (_, _) =>
        {
            if (_loading) return;
            set(toggle.IsChecked);
            ApplyNow();
        };
        return ControlRow(left, toggle);
    }

    Grid BuildSliderRow(string title, string? description, double min, double max, double value, string unit,
        Action<double> onChanged, out SquircleSlider slider, out TextBox input)
    {
        var left = LabelStack(title, description, _font, _text, _subtle);
        slider = new SquircleSlider(_theme)
        {
            Minimum = min,
            Maximum = max,
            Step = 1,
            Value = value,
            Width = 140,
        };
        AutomationProperties.SetName(slider, title);
        if (!string.IsNullOrWhiteSpace(description)) AutomationProperties.SetHelpText(slider, description);
        input = new TextBox
        {
            Text = ((int)Math.Round(Math.Clamp(value, min, max), MidpointRounding.AwayFromZero)).ToString(),
            Width = 36,
            MinWidth = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent,
            Foreground = _theme.Text,
            CaretBrush = _theme.Text,
            SelectionBrush = _theme.Accent,
            FontFamily = _font,
            FontSize = 14,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null,
        };
        InputMethod.SetIsInputMethodEnabled(input, false);
        TextOptions.SetTextFormattingMode(input, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(input, TextRenderingMode.Grayscale);
        var unitLabel = new TextBlock
        {
            Text = unit,
            FontFamily = _font,
            FontSize = 12,
            Foreground = _subtle,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 0, 0),
        };
        Typo.Crisp(unitLabel);
        var valueInner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        valueInner.Children.Add(input);
        valueInner.Children.Add(unitLabel);
        var valueBox = new SquircleSurface
        {
            Width = 64,
            Height = 32,
            Radius = 8,
            Background = _theme.Field,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 0, 6, 0),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = valueInner,
        };

        var s = slider;
        var box = input;
        bool invalid = false, settingText = false;
        string RangeHint() => Loc.T("Enter a whole number between {0} and {1}", (int)min, (int)max);
        void SetText(string text)
        {
            settingText = true;
            box.Text = text;
            settingText = false;
        }
        void SetInvalid(bool on)
        {
            if (invalid == on) return;
            invalid = on;
            valueBox.BorderBrush = on ? _theme.Danger : _theme.Border;
            valueBox.ToolTip = on ? RangeHint() : null;
        }
        string CurrentText() => ((int)Math.Round(s.Value, MidpointRounding.AwayFromZero)).ToString();
        bool CommitText(bool fromBlur)
        {
            if (double.TryParse(box.Text.Trim(), out double parsed) && !double.IsNaN(parsed) && !double.IsInfinity(parsed))
            {
                double v = Math.Clamp(Math.Round(parsed, MidpointRounding.AwayFromZero), min, max);
                SetInvalid(false);
                s.SetValue(v, notify: true);
                SetText(((int)Math.Round(s.Value, MidpointRounding.AwayFromZero)).ToString());
                return true;
            }
            // 非法输入不再静默回退：红边 + 悬停提示说明允许范围；失焦时恢复上次有效值。
            if (fromBlur)
            {
                SetText(CurrentText());
                SetInvalid(false);
            }
            else
            {
                SetInvalid(true);
                box.SelectAll();
            }
            return false;
        }

        AutomationProperties.SetName(box, title);
        AutomationProperties.SetHelpText(box, RangeHint());
        box.GotKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(new Action(() => box.SelectAll()), DispatcherPriority.Input);
        box.PreviewTextInput += (_, e) =>
        {
            foreach (char c in e.Text)
            {
                if (c < '0' || c > '9') { e.Handled = true; break; }
            }
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (CommitText(fromBlur: false)) Keyboard.ClearFocus();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SetText(CurrentText());
                SetInvalid(false);
                Keyboard.ClearFocus();
            }
        };
        box.LostFocus += (_, _) => CommitText(fromBlur: true);
        box.TextChanged += (_, _) => { if (!settingText && invalid) SetInvalid(false); };

        s.ValueChanged += (_, _) =>
        {
            SetText(((int)Math.Round(s.Value, MidpointRounding.AwayFromZero)).ToString());
            SetInvalid(false);
            onChanged(s.Value);
        };

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Width = 220,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        right.Children.Add(s);
        right.Children.Add(valueBox);
        return ControlRow(left, right);
    }

    UIElement BuildIslandPositionRow()
    {
        string title = Loc.T("Music island position");
        var left = LabelStack(title, null, _font, _text, _subtle);
        string[] positions = ["auto", "top", "bottom"];
        var labels = new[] { Loc.T("Auto (follow Dock)"), Loc.T("Top"), Loc.T("Bottom") };
        int selected = Math.Max(0, Array.IndexOf(positions, DockSettings.NormalizeIslandPosition(_settings.IslandPosition)));
        var combo = new SquircleCombo(_theme, 220);
        AutomationProperties.SetName(combo, title);
        combo.SetItems(labels, selected);
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            string pos = positions[combo.SelectedIndex];
            if (DockSettings.NormalizeIslandPosition(_settings.IslandPosition) == pos) return;
            _settings.IslandPosition = pos;
            ScheduleApply();
        };
        return ControlRow(left, combo);
    }

    FrameworkElement BuildDesktopExitStyleRow()
    {
        string title = Loc.T("Desktop exit style");
        string desc = Loc.T("Only applies to desktop-only mode: how the Dock leaves after a maximized window hides it or edge reveal ends.");
        var left = LabelStack(title, desc, _font, _text, _subtle);
        string[] styles = ["slide", "instant"];
        var labels = new[] { Loc.T("Slide out"), Loc.T("Instant hide") };
        int selected = Math.Max(0, Array.IndexOf(styles, DockSettings.NormalizeDesktopExitStyle(_settings.DesktopExitStyle)));
        var combo = new SquircleCombo(_theme, 220);
        AutomationProperties.SetName(combo, title);
        AutomationProperties.SetHelpText(combo, desc);
        combo.SetItems(labels, selected);
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            string style = styles[combo.SelectedIndex];
            if (DockSettings.NormalizeDesktopExitStyle(_settings.DesktopExitStyle) == style) return;
            _settings.DesktopExitStyle = style;
            ScheduleApply();
        };
        return ControlRow(left, combo);
    }

    UIElement BuildDockPositionRow()
    {
        string title = Loc.T("Dock position");
        var left = LabelStack(title, null, _font, _text, _subtle);
        string[] positions = ["top", "bottom"];
        var labels = new[] { Loc.T("Top"), Loc.T("Bottom") };
        int selected = Math.Max(0, Array.IndexOf(positions, DockSettings.NormalizePosition(_settings.Position)));
        var combo = new SquircleCombo(_theme, 220);
        AutomationProperties.SetName(combo, title);
        combo.SetItems(labels, selected);
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            string pos = positions[combo.SelectedIndex];
            if (DockSettings.NormalizePosition(_settings.Position) == pos) return;
            _settings.Position = pos;
            ScheduleApply();
        };
        return ControlRow(left, combo);
    }

    UIElement BuildThemeRow()
    {
        string title = Loc.T("Appearance mode");
        var left = LabelStack(title, null, _font, _text, _subtle);
        string[] modes = ["system", "light", "dark"];
        var labels = new[] { Loc.T("Follow system"), Loc.T("Light"), Loc.T("Dark") };
        int selected = Math.Max(0, Array.IndexOf(modes, DockSettings.NormalizeTheme(_settings.Theme)));
        var combo = new SquircleCombo(_theme, 220);
        AutomationProperties.SetName(combo, title);
        combo.SetItems(labels, selected);
        _themeCombo = combo;
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            string mode = modes[combo.SelectedIndex];
            if (DockSettings.NormalizeTheme(_settings.Theme) == mode) return;
            _settings.Theme = mode;
            _pendingFocus = "theme";
            ApplyNow();
            Dispatcher.BeginInvoke(new Action(_reopen), DispatcherPriority.Background);
        };
        return ControlRow(left, combo);
    }

    UIElement BuildLanguageRow()
    {
        string title = Loc.T("Language");
        var left = LabelStack(title, null, _font, _text, _subtle);
        var names = Loc.Languages.Select(Loc.LanguageName).ToList();
        var combo = new SquircleCombo(_theme, 220);
        AutomationProperties.SetName(combo, title);
        combo.SetItems(names, Math.Max(0, Array.IndexOf(Loc.Languages, _settings.Language ?? "")));
        _languageCombo = combo;
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            _settings.Language = Loc.Languages[combo.SelectedIndex];
            ApplyNow();
            _pendingFocus = "language";
            Dispatcher.BeginInvoke(new Action(_reopen), DispatcherPriority.Background);
        };
        return ControlRow(left, combo);
    }

    UIElement BuildDisplayRow(List<Display> displays)
    {
        string title = Loc.T("Dock display");
        var left = LabelStack(title, null, _font, _text, _subtle);
        var choices = new List<(string Label, string Device)> { (Loc.T("Primary"), "") };
        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].IsPrimary) continue;
            choices.Add((Displays.FriendlyName(displays[i], i), displays[i].DeviceName));
        }
        if (_settings.Display.Length > 0 && !choices.Any(c => string.Equals(c.Device, _settings.Display, StringComparison.OrdinalIgnoreCase)))
            choices.Add((Loc.T("{0} (disconnected)", _settings.Display), _settings.Display));

        var combo = new SquircleCombo(_theme, 220);
        AutomationProperties.SetName(combo, title);
        combo.SetItems(choices.Select(c => c.Label).ToList(),
            Math.Max(0, choices.FindIndex(c => string.Equals(c.Device, _settings.Display, StringComparison.OrdinalIgnoreCase))));
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            _settings.Display = choices[combo.SelectedIndex].Device;
            ApplyNow();
        };
        return ControlRow(left, combo);
    }

    UIElement ActionRow(string text, Action action)
    {
        var label = new TextBlock
        {
            Text = text,
            FontFamily = _font,
            FontSize = 14,
            Foreground = _theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typo.Crisp(label);
        var chevron = new TextBlock
        {
            Text = "\u203A",
            FontFamily = _font,
            FontSize = 16,
            Foreground = _theme.Muted,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Typo.Crisp(chevron);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(label);
        Grid.SetColumn(chevron, 1);
        grid.Children.Add(chevron);
        var row = new SquircleButton(_theme)
        {
            Background = Brushes.Transparent,
            NormalBackground = Brushes.Transparent,
            HoverBackground = _theme.RowHover,
            PressedBackground = _theme.RowPressed,
            Radius = 10,
            MinHeight = 52,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(8, 2, 8, 2),
            Cursor = Cursors.Hand,
            Child = grid,
        };
        AutomationProperties.SetName(row, text);
        row.Click += (_, _) =>
        {
            FlushApply();
            action();
        };
        return row;
    }

    // ── 窗口缩放（无边框透明窗口，手动边缘/角落拖动）────────

    static readonly ControlTemplate TransparentThumbTemplate = CreateTransparentThumbTemplate();

    static ControlTemplate CreateTransparentThumbTemplate()
    {
        var template = new ControlTemplate(typeof(Thumb));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        template.VisualTree = border;
        template.Seal();
        return template;
    }

    void AddResizeGrips(Grid host)
    {
        const double edge = 5, corner = 12;
        Thumb Make(HorizontalAlignment h, VerticalAlignment v, Cursor cursor,
            bool left, bool top, bool right, bool bottom, double width, double height)
        {
            var thumb = new Thumb
            {
                HorizontalAlignment = h,
                VerticalAlignment = v,
                Cursor = cursor,
                Focusable = false,
                IsTabStop = false,
                // 用显式全透明模板替代系统/Fluent 默认 Thumb 模板：默认模板自带浅色底，
                // 即使 Opacity=0.01 也会在四个圆角缺口处露出一个浅色小方块（看着像直角阴影）。
                Template = TransparentThumbTemplate,
            };
            if (!double.IsNaN(width)) thumb.Width = width;
            if (!double.IsNaN(height)) thumb.Height = height;
            Grid.SetRowSpan(thumb, 3);
            Panel.SetZIndex(thumb, 50);
            thumb.DragDelta += (_, e) => ResizeBy(e.HorizontalChange, e.VerticalChange, left, top, right, bottom);
            return thumb;
        }

        host.Children.Add(Make(HorizontalAlignment.Left, VerticalAlignment.Stretch, Cursors.SizeWE, true, false, false, false, edge, double.NaN));
        host.Children.Add(Make(HorizontalAlignment.Right, VerticalAlignment.Stretch, Cursors.SizeWE, false, false, true, false, edge, double.NaN));
        host.Children.Add(Make(HorizontalAlignment.Stretch, VerticalAlignment.Top, Cursors.SizeNS, false, true, false, false, double.NaN, edge));
        host.Children.Add(Make(HorizontalAlignment.Stretch, VerticalAlignment.Bottom, Cursors.SizeNS, false, false, false, true, double.NaN, edge));
        host.Children.Add(Make(HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE, true, true, false, false, corner, corner));
        host.Children.Add(Make(HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW, false, true, true, false, corner, corner));
        host.Children.Add(Make(HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW, true, false, false, true, corner, corner));
        host.Children.Add(Make(HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE, false, false, true, true, corner, corner));
    }

    void ResizeBy(double dx, double dy, bool left, bool top, bool right, bool bottom)
    {
        if (WindowState != WindowState.Normal) return;
        if (right) Width = Math.Max(MinWidth, Width + dx);
        if (bottom) Height = Math.Max(MinHeight, Height + dy);
        if (left)
        {
            double w = Math.Max(MinWidth, Width - dx);
            Left += Width - w;
            Width = w;
        }
        if (top)
        {
            double h = Math.Max(MinHeight, Height - dy);
            Top += Height - h;
            Height = h;
        }
    }

    // ── 应用防抖 ─────────────────────────────────────────────

    void ScheduleApply()
    {
        _pendingApply = true;
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    void FlushApply()
    {
        _applyTimer.Stop();
        if (!_pendingApply) return;
        _pendingApply = false;
        ShowSaveResult(_apply());
    }

    void ApplyNow()
    {
        _applyTimer.Stop();
        _pendingApply = false;
        ShowSaveResult(_apply());
    }

    void ShowSaveResult(bool ok)
    {
        if (_saveNoticeBox is null) return;
        _saveNoticeBox.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
    }
}

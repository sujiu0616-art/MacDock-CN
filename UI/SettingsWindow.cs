using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// MacDock 设置窗口：自绘深/浅色卡片界面，所有圆角统一走 <see cref="Squircle"/>。
/// 改动在 40ms 防抖后应用（滑块拖动中 Dock 实时预览）；关闭时先落盘未应用的变化。
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    readonly DockSettings _settings;
    readonly Action _apply;
    readonly Action<bool> _setAutoStart;
    readonly Action _reopen;
    readonly Action _addApp;
    readonly Action _quit;
    readonly UiTheme _theme;
    readonly Brush _text, _subtle;
    readonly FontFamily _font = Typo.Ui;
    readonly DispatcherTimer _applyTimer;
    bool _loading = true;
    bool _pendingApply;

    public SettingsWindow(DockSettings settings, Action apply, bool autoStart, Action<bool> setAutoStart,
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
        Closed += (_, _) => { _updateCts?.Cancel(); FlushApply(); };

        Title = Loc.T("{0} Settings", AppInfo.Name);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 640;
        MinHeight = 480;
        // 初始尺寸按工作区比例算，不写死；窗口可自由拖动边缘缩放，内容按宽度自适应单/双列。
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(1180, Math.Max(MinWidth, workArea.Width * 0.82));
        Height = Math.Min(920, Math.Max(MinHeight, workArea.Height * 0.86));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = _font;
        Foreground = _text;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        var content = new StackPanel { Margin = new Thickness(22, 8, 22, 20) };

        // ── 外观 ─────────────────────────────────────────────
        UIElement themeRow = BuildThemeRow();
        Grid ratioRow = BuildSliderRow(Loc.T("Magnification ratio"), Loc.T("How much an icon grows under the pointer"), 100, 200,
            Math.Clamp(Math.Round(_settings.MagnificationRatio * 100), 100, 200), "%",
            v =>
            {
                _settings.SetMagnificationRatio(v / 100.0);
                ScheduleApply();
            }, out var ratioSlider, out var ratioInput);
        ratioRow.IsEnabled = _settings.Magnification;
        ratioSlider.IsEnabled = _settings.Magnification;
        ratioInput.IsEnabled = _settings.Magnification;

        Grid iconRow = BuildSliderRow(Loc.T("Icon size"), Loc.T("Resting size of Dock icons"), 24, 96, _settings.IconSize, "px",
            v =>
            {
                double ratio = Math.Clamp(ratioSlider.Value / 100.0, DockSettings.MinMagnificationRatio, DockSettings.MaxMagnificationRatio);
                _settings.IconSize = Math.Round(v);
                _settings.SetMagnificationRatio(ratio);
                ratioSlider.SetValue(Math.Clamp(Math.Round(_settings.MagnificationRatio * 100), 100, 200), notify: false);
                ratioInput.Text = ((int)Math.Round(ratioSlider.Value)).ToString();
                ScheduleApply();
            }, out var iconSlider, out var iconInput);

        Grid magnifyRow = BuildToggleRow(Loc.T("Magnify icons under the pointer"), null, _settings.Magnification, v =>
        {
            _settings.Magnification = v;
            ratioRow.IsEnabled = v;
            ratioSlider.IsEnabled = v;
            ratioInput.IsEnabled = v;
        });

        var appearance = Section(Loc.T("Appearance"), themeRow, iconRow, magnifyRow, ratioRow);

        // ── Dock ─────────────────────────────────────────────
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
            bool auto = _settings.AutoHide;
            residentRow.Visibility = auto ? Visibility.Collapsed : Visibility.Visible;
            bool desktopOnly = !auto && !_settings.ResidentOnMaximized;
            revealRow.Visibility = desktopOnly ? Visibility.Visible : Visibility.Collapsed;
            exitStyleRow.Visibility = desktopOnly ? Visibility.Visible : Visibility.Collapsed;
            // 离屏幕边缘距离在所有模式（自动隐藏 / 始终常驻 / 仅桌面常驻）都显示并可调。
            edgeGapRow.Visibility = Visibility.Visible;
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
            dockRows.Add(BuildToggleRow(Loc.T("Follow the pointer to the top edge of another display"), null,
                _settings.FollowPointer, v => _settings.FollowPointer = v));
        }
        RefreshDockRows();
        var dockSection = Section(Loc.T("Dock"), dockRows.ToArray());

        // ── 打游戏勿扰（两项收在同一分区，快捷键作为说明）──
        string shortcut = _settings.GameModeHotkey.Replace("+", " + ");
        var gameModeRows = new UIElement[]
        {
            BuildToggleRow(Loc.T("Game Mode"),
                Loc.T("Suppress notification bouncing (and keep the Dock from lingering for notifications)") + "\n" + Loc.T("Shortcut: {0}", shortcut),
                _settings.GameMode, v => _settings.GameMode = v),
            BuildToggleRow(Loc.T("Turn Game Mode on while a full-screen app is in front"), null,
                _settings.GameModeAuto, v => _settings.GameModeAuto = v),
        };
        var gameModeSection = Section(Loc.T("Game Mode"), gameModeRows);

        // ── 功能 ─────────────────────────────────────────────
        UIElement islandPositionRow = BuildIslandPositionRow();
        var islandToggle = BuildToggleRow(Loc.T("Show the music island while something is playing"),
            Loc.T("Show a compact now-playing island at the top while media is playing"),
            _settings.MusicIsland, v =>
            {
                _settings.MusicIsland = v;
                islandPositionRow.IsEnabled = v;
            });
        islandPositionRow.IsEnabled = _settings.MusicIsland;
        var featuresSection = Section(Loc.T("Features"), islandToggle, islandPositionRow);

        // ── 系统 ─────────────────────────────────────────────
        var systemSection = Section(Loc.T("System"),
            BuildToggleRow(Loc.T("Start with Windows"), null, autoStart, v => _setAutoStart(v)),
            BuildLanguageRow());

        // ── 快捷操作（与 Dock 空白处右键菜单一致）────────────
        var quickSection = Section(Loc.T("Quick actions"),
            ActionRow(Loc.T("Add app to Launchpad"), _addApp));

        // ── 响应式仪表盘卡片：宽窗口两列，窄窗口单列 ─────────
        var cardsGrid = new Grid();
        cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var leftColumn = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        var rightColumn = new StackPanel { Margin = new Thickness(7, 0, 0, 0) };
        Grid.SetColumn(rightColumn, 1);
        cardsGrid.Children.Add(leftColumn);
        cardsGrid.Children.Add(rightColumn);
        FrameworkElement[] wideLeft = [dockSection, featuresSection, systemSection];
        FrameworkElement[] wideRight = [appearance, gameModeSection, quickSection];
        FrameworkElement[] narrowOrder = [dockSection, appearance, featuresSection, gameModeSection, systemSection, quickSection];
        bool wideLayout = false;
        void ArrangeCards(double availableWidth)
        {
            bool wide = availableWidth >= 860;
            if (wide == wideLayout && leftColumn.Children.Count > 0) return;
            wideLayout = wide;
            leftColumn.Children.Clear();
            rightColumn.Children.Clear();
            if (!wide)
            {
                cardsGrid.ColumnDefinitions[1].Width = new GridLength(0);
                rightColumn.Visibility = Visibility.Collapsed;
                leftColumn.Margin = new Thickness(0);
                foreach (var card in narrowOrder) leftColumn.Children.Add(card);
            }
            else
            {
                cardsGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                rightColumn.Visibility = Visibility.Visible;
                leftColumn.Margin = new Thickness(0, 0, 7, 0);
                rightColumn.Margin = new Thickness(7, 0, 0, 0);
                foreach (var card in wideLeft) leftColumn.Children.Add(card);
                foreach (var card in wideRight) rightColumn.Children.Add(card);
            }
        }
        cardsGrid.SizeChanged += (_, e) => { if (e.NewSize.Width > 0) ArrangeCards(e.NewSize.Width); };
        ArrangeCards(Math.Max(0, Width - 80));
        content.Children.Add(cardsGrid);

        // ── 关于：版本信息 / 软件更新 / 项目与组件（通栏）─────
        content.Children.Add(AboutSection());

        // ── 页脚：版本号 + 退出 ──────────────────────────────
        content.Children.Add(Footer());

        var scroll = new SquircleScrollViewer(content, _theme);

        var frame = new SquircleSurface
        {
            Background = _theme.Window,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 18,
            Margin = new Thickness(18),
            Effect = new DropShadowEffect
            {
                BlurRadius = 30,
                ShadowDepth = 7,
                Direction = 270,
                Opacity = dark ? 0.5 : 0.24,
                Color = Colors.Black,
            },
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
        AddResizeGrips(layout);
        frame.Child = layout;
        Content = frame;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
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

    // ── 标题栏 / 页脚 ─────────────────────────────────────────

    UIElement BuildTitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent, Height = 56 };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var heading = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 0, 0),
        };
        var title = new TextBlock
        {
            Text = Loc.T("Settings"),
            FontFamily = _font,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = _theme.Text,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        Typo.Crisp(title);
        var subtitle = new TextBlock
        {
            Text = AppInfo.Name,
            FontFamily = _font,
            FontSize = 12,
            Foreground = _theme.Muted,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 0, 4),
        };
        Typo.Crisp(subtitle);
        heading.Children.Add(title);
        heading.Children.Add(subtitle);
        bar.Children.Add(heading);

        var glyph = new TextBlock
        {
            Text = "\uE8BB",
            FontFamily = Typo.Icons,
            FontSize = 11,
            Foreground = _theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new SquircleSurface
        {
            Width = 28,
            Height = 28,
            Radius = 14,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            Cursor = Cursors.Hand,
            Child = glyph,
        };
        close.MouseEnter += (_, _) => close.Background = _theme.CloseHover;
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        // 必须拦住 MouseDown：标题栏的 DragMove 挂在冒泡上，不拦的话点叉会进入拖动、吞掉 MouseUp。
        close.MouseLeftButtonDown += (_, e) => { e.Handled = true; };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(); };
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);
        return bar;
    }

    UIElement Footer()
    {
        var grid = new Grid { Margin = new Thickness(4, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string version = AppInfo.Version;
        var label = new TextBlock
        {
            Text = Loc.T("Version {0}", version),
            FontFamily = _font,
            FontSize = 11.5,
            Foreground = _theme.Muted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typo.Crisp(label);
        grid.Children.Add(label);

        var quit = new SquircleSurface
        {
            Background = _theme.Field,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 9,
            Padding = new Thickness(14, 7, 14, 7),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = Loc.T("Quit {0}", AppInfo.Name),
                FontFamily = _font,
                FontSize = 12.5,
                Foreground = _theme.Text,
            },
        };
        quit.MouseEnter += (_, _) => quit.Background = _theme.FieldHover;
        quit.MouseLeave += (_, _) => quit.Background = _theme.Field;
        quit.MouseLeftButtonUp += (_, e) => { e.Handled = true; _quit(); };
        Grid.SetColumn(quit, 1);
        grid.Children.Add(quit);
        return grid;
    }

    // ── 分区与行 ─────────────────────────────────────────────

    FrameworkElement Section(string heading, params UIElement[] rows)
    {
        var body = new StackPanel();
        var headRow = new Grid { Margin = new Thickness(2, 0, 2, 9) };
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var head = new TextBlock
        {
            Text = heading,
            FontFamily = _font,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = _theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typo.Crisp(head);
        headRow.Children.Add(head);
        var accent = new SquircleSurface
        {
            Width = 22,
            Height = 4,
            Radius = 2,
            Background = _theme.Accent,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(accent, 1);
        headRow.Children.Add(accent);
        body.Children.Add(headRow);
        foreach (var row in rows) body.Children.Add(row);
        return new SquircleSurface
        {
            Background = _theme.Card,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 18,
            Padding = new Thickness(18, 15, 18, 11),
            Margin = new Thickness(0, 0, 0, 14),
            Child = body,
        };
    }

    static StackPanel LabelStack(string title, string? description, FontFamily font, Brush text, Brush muted, double titleSize = 13.5)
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
                FontSize = 11.5,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
                LineHeight = 16,
            };
            Typo.Crisp(desc);
            stack.Children.Add(desc);
        }
        return stack;
    }

    static Grid ControlRow(StackPanel left, FrameworkElement control)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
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
            Width = 210,
        };
        input = new TextBox
        {
            Text = ((int)Math.Round(Math.Clamp(value, min, max))).ToString(),
            Width = 34,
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
            FontSize = 12.5,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null,
        };
        TextOptions.SetTextFormattingMode(input, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(input, TextRenderingMode.Grayscale);
        var unitLabel = new TextBlock
        {
            Text = unit,
            FontFamily = _font,
            FontSize = 11.5,
            Foreground = _subtle,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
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
            Width = 72,
            Height = 28,
            Radius = 7,
            Background = _theme.Field,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = valueInner,
        };

        var s = slider;
        var box = input;
        void CommitText()
        {
            if (double.TryParse(box.Text.Trim(), out double parsed))
            {
                double v = Math.Clamp(Math.Round(parsed), min, max);
                s.SetValue(v, notify: true);
                box.Text = ((int)Math.Round(s.Value)).ToString();
            }
            else box.Text = ((int)Math.Round(s.Value)).ToString();
        }

        box.GotKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(new Action(() => box.SelectAll()), DispatcherPriority.Input);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitText();
                Keyboard.ClearFocus();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                box.Text = ((int)Math.Round(s.Value)).ToString();
                Keyboard.ClearFocus();
            }
        };
        box.LostFocus += (_, _) => CommitText();

        s.ValueChanged += (_, _) =>
        {
            box.Text = ((int)Math.Round(s.Value)).ToString();
            onChanged(s.Value);
        };

        var right = new StackPanel
        {
            Width = 210,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
        };
        right.Children.Add(valueBox);
        s.Margin = new Thickness(0, 2, 0, 0);
        right.Children.Add(s);
        return ControlRow(left, right);
    }

    UIElement BuildIslandPositionRow()
    {
        var left = LabelStack(Loc.T("Music island position"), null, _font, _text, _subtle);
        string[] positions = ["auto", "top", "bottom"];
        var labels = new[] { Loc.T("Auto (follow Dock)"), Loc.T("Top"), Loc.T("Bottom") };
        int selected = Math.Max(0, Array.IndexOf(positions, DockSettings.NormalizeIslandPosition(_settings.IslandPosition)));
        var combo = new SquircleCombo(_theme, 210);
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
        var left = LabelStack(Loc.T("Desktop exit style"),
            Loc.T("Only applies to desktop-only mode: how the Dock leaves after a maximized window hides it or edge reveal ends."),
            _font, _text, _subtle);
        string[] styles = ["slide", "instant"];
        var labels = new[] { Loc.T("Slide out"), Loc.T("Instant hide") };
        int selected = Math.Max(0, Array.IndexOf(styles, DockSettings.NormalizeDesktopExitStyle(_settings.DesktopExitStyle)));
        var combo = new SquircleCombo(_theme, 210);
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
        var left = LabelStack(Loc.T("Dock position"), null, _font, _text, _subtle);
        string[] positions = ["top", "bottom"];
        var labels = new[] { Loc.T("Top"), Loc.T("Bottom") };
        int selected = Math.Max(0, Array.IndexOf(positions, DockSettings.NormalizePosition(_settings.Position)));
        var combo = new SquircleCombo(_theme, 210);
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
        var left = LabelStack(Loc.T("Appearance mode"), null, _font, _text, _subtle);
        string[] modes = ["system", "light", "dark"];
        var labels = new[] { Loc.T("Follow system"), Loc.T("Light"), Loc.T("Dark") };
        int selected = Math.Max(0, Array.IndexOf(modes, DockSettings.NormalizeTheme(_settings.Theme)));
        var combo = new SquircleCombo(_theme, 210);
        combo.SetItems(labels, selected);
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            string mode = modes[combo.SelectedIndex];
            if (DockSettings.NormalizeTheme(_settings.Theme) == mode) return;
            _settings.Theme = mode;
            ApplyNow();
            Dispatcher.BeginInvoke(new Action(_reopen), DispatcherPriority.Background);
        };
        return ControlRow(left, combo);
    }

    UIElement BuildLanguageRow()
    {
        var left = LabelStack(Loc.T("Language"), null, _font, _text, _subtle);
        var names = Loc.Languages.Select(Loc.LanguageName).ToList();
        var combo = new SquircleCombo(_theme, 210);
        combo.SetItems(names, Math.Max(0, Array.IndexOf(Loc.Languages, _settings.Language ?? "")));
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedIndex < 0) return;
            _settings.Language = Loc.Languages[combo.SelectedIndex];
            ApplyNow();
            Dispatcher.BeginInvoke(new Action(_reopen), DispatcherPriority.Background);
        };
        return ControlRow(left, combo);
    }

    UIElement BuildDisplayRow(List<Display> displays)
    {
        var left = LabelStack(Loc.T("Dock display"), null, _font, _text, _subtle);
        var choices = new List<(string Label, string Device)> { (Loc.T("Primary"), "") };
        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].IsPrimary) continue;
            choices.Add((Displays.FriendlyName(displays[i], i), displays[i].DeviceName));
        }
        if (_settings.Display.Length > 0 && !choices.Any(c => string.Equals(c.Device, _settings.Display, StringComparison.OrdinalIgnoreCase)))
            choices.Add((Loc.T("{0} (disconnected)", _settings.Display), _settings.Display));

        var combo = new SquircleCombo(_theme, 210);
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
            FontSize = 13,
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
        // 和其他卡片的行一样直接放在卡片底色上，不再套一层更亮的背景（避免“卡片套卡片”）。
        var row = new SquircleSurface
        {
            Background = Brushes.Transparent,
            Radius = 9,
            Padding = new Thickness(8, 7, 8, 7),
            Margin = new Thickness(-8, 4, -8, 4),
            Cursor = Cursors.Hand,
            Child = grid,
        };
        row.MouseEnter += (_, _) => row.Background = _theme.RowHover;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            FlushApply();
            action();
        };
        return row;
    }

    // ── 窗口缩放（无边框透明窗口，手动边缘/角落拖动）────────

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
                Background = Brushes.Transparent,
                Cursor = cursor,
                Opacity = 0.01,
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
        _apply();
    }

    void ApplyNow()
    {
        _applyTimer.Stop();
        _pendingApply = false;
        _apply();
    }
}

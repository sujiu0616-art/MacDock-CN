using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// macOS 的启动台：当前显示器的工作区整块盖上玻璃，开始菜单里的应用铺成 7 × 4 的图标栅格，
/// 顶部是搜索框（认得拼音首字母：「wx」找得到「微信」），底部页码点，方向键 / 滚轮翻页，
/// 回车启动，Esc 或点空白处关闭。
///
/// 图标、文字和搜索框画在一个透明的分层窗口里（半透明的图标和文字只有分层窗口画得了），
/// 磨砂背景在它下面单独一个窗口（<see cref="LaunchpadGlass"/>）：打开前抓一帧屏幕模糊成壁纸，
/// 上面盖一层 <see cref="GlassStyle"/> 的启动台着色。
/// </summary>
internal sealed class LaunchpadWindow : Window
{
    // 尺寸都是 DIU：150% 缩放下 1 DIU = 1.5 物理像素，所以 84 DIU 的图标 = 126 物理像素
    // macOS 的启动台在 1707 DIU 宽的屏上大约是 7 列 × 4 行铺满 80% 宽：格子 200、图标 120。
    static readonly long _startedAt = Environment.TickCount64;   // 进程启动（类初始化）时刻，用于量"多久看到窗口"
    const double CellWidth = 200;
    const double CellHeight = 190;
    const double IconSize = 96;   // 用户要求缩小：120 -> 96（格子不变，图标小一圈、留白更多）
    const double SearchWidth = 380;
    const double SearchHeight = 38;

    // 只做淡入淡出：缩放整屏可视树会每帧重新栅格化（2560×1600），这是之前"不丝滑"的根因
    // 用 readonly 而不是 const：const 会被编译器折叠，AnimateIn/AnimateOut 里的动画分支
    // 就永远编译不到，白吃两条 CS0162 警告（2026-11-29 审计）。
    static readonly int EntranceMs = 0;     // 0 = 不做动画，直接出现（用户要求"不要动画"）
    static readonly int ExitMs = 0;         // 0 = 直接消失


    static readonly FontFamily Font = Typo.Ui;
    static readonly FontFamily IconFont = Typo.Icons;

    static readonly Brush DarkText = Frozen(0xF5, 0xF5, 0xF7);
    static readonly Brush LightText = Frozen(0x1D, 0x1D, 0x1F);
    static readonly Brush DarkSubtle = Frozen(0xAD, 0xAD, 0xB4);
    static readonly Brush LightSubtle = Frozen(0x5C, 0x5C, 0x60);
    static readonly Brush DarkHover = Frozen(0xFF, 0xFF, 0xFF, 0x0F);
    static readonly Brush LightHover = Frozen(0x00, 0x00, 0x00, 0x16);
    static readonly Brush DarkSelected = Frozen(0xFF, 0xFF, 0xFF, 0x1C);
    static readonly Brush LightSelected = Frozen(0x00, 0x00, 0x00, 0x24);
    static readonly Brush DarkOutline = Frozen(0xFF, 0xFF, 0xFF, 0x24);
    static readonly Brush LightOutline = Frozen(0x00, 0x00, 0x00, 0x1F);
    static readonly Brush DarkBubble = Frozen(0x0A, 0x0A, 0x0E, 0xCC);
    static readonly Brush LightBubble = Frozen(0xFF, 0xFF, 0xFF, 0xE6);
    static readonly Brush DarkDotOn = Frozen(0xFF, 0xFF, 0xFF, 0xE6);
    static readonly Brush DarkDotOff = Frozen(0xFF, 0xFF, 0xFF, 0x4D);
    static readonly Brush LightDotOn = Frozen(0x00, 0x00, 0x00, 0xC8);
    static readonly Brush LightDotOff = Frozen(0x00, 0x00, 0x00, 0x61);
    static readonly Brush DarkField = Frozen(0xFF, 0xFF, 0xFF, 0x1F);
    static readonly Brush DarkFieldBorder = Frozen(0xFF, 0xFF, 0xFF, 0x38);
    static readonly Brush LightField = Frozen(0xFF, 0xFF, 0xFF, 0xB8);   // 浅色下：白 72%，压在亮底上也能看清
    static readonly Brush LightFieldBorder = Frozen(0x00, 0x00, 0x00, 0x1F);

    static LaunchpadWindow? _open;

    /// <summary>True while the launchpad covers the screen: the dock hides itself, as on macOS.</summary>
    public static event Action<bool>? OpenChanged;

    readonly LaunchpadGlass _glass = new();
    readonly Display _display;
    readonly double _fit;                       // 小屏幕 / 高缩放下把整组内容等比缩小
    readonly Grid _root = new();
    readonly Grid _grid = new();                // 7 × 4 图标栅格
    readonly StackPanel _dots = new();
    readonly TextBox _search;
    readonly SquircleSurface _searchBox;
    readonly TextBlock _placeholder;
    readonly TextBlock _message;
    readonly ScaleTransform _entrance = new(1, 1);   // 保持 1：不做整屏缩放动画
    readonly CancellationTokenSource _cancel = new();
    readonly List<TileView> _tiles = [];
    readonly Brush _text, _subtle, _tileHover, _tileSelected, _tileOutline, _bubble, _bubbleText, _dotOn, _dotOff;

    List<LaunchpadEntry> _all = [];
    List<LaunchpadEntry> _results = [];
    int _selected;      // 在 _results 里的序号
    int _page;          // 当前页
    int _hoverSlot = -1;
    int _wheel;
    int _dotCount = -1;
    IntPtr _hwnd;
    bool _scanning = true;
    bool _shown;
    DateTime _openedAt;   // 点空白关闭的宽限期起点（见 backdrop 的点击处理）
    bool _closing;
    readonly long _openStartTick = Environment.TickCount64;   // 构造/点击时刻，量启动台多久出来

    // 退场动画的兜底：动画 Completed 有可能不触发（窗口被遮挡、渲染时钟停了），
    // 那时 _closing 会永远为 true，之后再按 Esc 就被 "if (_closing) return" 挡住 —— 只能重启。
    readonly System.Windows.Threading.DispatcherTimer _closeWatchdog = new() { Interval = TimeSpan.FromMilliseconds(700) };

    LaunchpadWindow()
    {
        // 配色跟系统主题走（macOS 的启动台也是）：深色=暗玻璃+白字，浅色=白玻璃+深字。
        // 之前按壁纸亮度翻配色，但玻璃遮罩仍按主题算，结果深色下出现"深字压深底"。
        bool dark = Theme.IsDark && !Environment.GetCommandLineArgs().Contains("--light");
        _text = dark ? DarkText : LightText;
        _subtle = dark ? DarkSubtle : LightSubtle;
        _tileHover = dark ? DarkHover : LightHover;
        _tileSelected = dark ? DarkSelected : LightSelected;
        _tileOutline = dark ? DarkOutline : LightOutline;
        _bubble = dark ? DarkBubble : LightBubble;
        _bubbleText = dark ? DarkText : LightText;
        _dotOn = dark ? DarkDotOn : LightDotOn;
        _dotOff = dark ? DarkDotOff : LightDotOff;

        // 启动台开在指针所在的那块屏上（mac 也是如此），没有指针就开在主屏。
        _display = GetCursorPos(out var cursor) ? Displays.FromPoint(cursor) : Displays.Primary();
        double workWidth = _display.Work.Width / _display.Scale, workHeight = _display.Work.Height / _display.Scale;
        // 0.84：整块栅格再收一档（图标、行距、标签一起小），留白多一点，
        // 接近 macOS Launchpad 那种"疏"的感觉。
        const double RestScale = 0.84;
        _fit = RestScale * Math.Min(1, Math.Min(
            (workWidth - 96) / (LaunchpadModel.Columns * CellWidth),
            (workHeight - 220) / (LaunchpadModel.Rows * CellHeight)));

        Typo.Crisp(this);
        Title = "MacDock Launchpad";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;                 // 半透明的图标、文字、搜索框
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;                             // 先躲在屏幕外，定位在 SourceInitialized 里做
        Top = -32000;
        Width = Math.Max(1, workWidth);
        Height = Math.Max(1, workHeight);

        _search = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = _text,
            CaretBrush = _text,
            SelectionBrush = _tileSelected,
            FontFamily = Font,
            FontSize = 14,
            Padding = new Thickness(0),
            MaxLength = 40,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        TextOptions.SetTextFormattingMode(_search, TextFormattingMode.Display);
        _search.TextChanged += (_, _) => OnSearchChanged();

        _placeholder = new TextBlock
        {
            Text = Loc.T("Search"),
            Foreground = _subtle,
            FontFamily = Font,
            FontSize = 14,
            Margin = new Thickness(3, 0, 0, 0), // 让开光标，否则插在第一笔上
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        var glyph = new TextBlock
        {
            Text = "\uE721", // Segoe Fluent Icons: 放大镜
            FontFamily = IconFont,
            FontSize = 12,
            Foreground = _subtle,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        var field = new Grid();
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(glyph, 0);
        Grid.SetColumn(_search, 1);
        Grid.SetColumn(_placeholder, 1);
        field.Children.Add(glyph);
        field.Children.Add(_placeholder);
        field.Children.Add(_search); // 放在占位文字上面，才点得到、输得进

        _searchBox = new SquircleSurface
        {
            Width = SearchWidth,
            Height = SearchHeight,
            Radius = SearchHeight / 2,
            Background = dark ? DarkField : LightField,
            BorderBrush = dark ? DarkFieldBorder : LightFieldBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 0, 13, 0),
            Child = field,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 36, 0, 22),
        };

        _message = new TextBlock
        {
            Text = Loc.T("Loading…"),
            Foreground = _subtle,
            FontFamily = Font,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        _dots.Orientation = Orientation.Horizontal;
        _dots.HorizontalAlignment = HorizontalAlignment.Center;
        _dots.Margin = new Thickness(0, 14, 0, 40);

        for (int i = 0; i < LaunchpadModel.Columns; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CellWidth) });
        for (int i = 0; i < LaunchpadModel.Rows; i++) _grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CellHeight) });
        _grid.HorizontalAlignment = HorizontalAlignment.Center;
        _grid.VerticalAlignment = VerticalAlignment.Center;
        _grid.ClipToBounds = false;   // 名字第二行要能画出来，不能被格子裁掉

        _root.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        _root.Opacity = 0;
        void OnBlankPressed()
        {
            // 从 Dock 图标点开时，这次点击的落点会落到刚出现的启动台上：宽限期内不当作"点空白"。
            if ((DateTime.UtcNow - _openedAt).TotalMilliseconds < 400) return;
            Close();
        }
        // 铺满的空白底板：点它就是"点空白处"，格子与搜索框在它上面，点击根本到不了这里。
        var backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        backdrop.MouseLeftButtonDown += (_, args) => { args.Handled = true; OnBlankPressed(); };
        Grid.SetRowSpan(backdrop, 3);
        _root.Children.Add(backdrop);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // 搜索框
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 图标栅格
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // 页码点
        Grid.SetRow(_searchBox, 0);
        Grid.SetRow(_grid, 1);
        Grid.SetRow(_message, 1);
        Grid.SetRow(_dots, 2);
        _root.Children.Add(_searchBox);
        _root.Children.Add(_grid);
        _root.Children.Add(_message);
        _root.Children.Add(_dots);
        // 缩放围绕中心：进入动画 0.9 → 1.0，小屏幕的等比缩小也在这里
        // Win+D / 显示桌面 会把启动台也最小化：macOS 这种情况下就是直接关掉。
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) Close();
        };

        _root.RenderTransformOrigin = new Point(0.5, 0.5);
        _root.RenderTransform = new TransformGroup { Children = { new ScaleTransform(_fit, _fit), _entrance } };
        // 缩放后的 _root 只覆盖屏幕中间 (fit) 那一块：外圈留白也必须能接住"点空白处"，
        // 否则点屏幕边缘的空白不会关闭启动台（用户报"有时候单击空白处退不出去"）。
        var shell = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        shell.MouseLeftButtonDown += (_, args) => { args.Handled = true; OnBlankPressed(); };
        shell.Children.Add(_root);
        Content = shell;

        _closeWatchdog.Tick += (_, _) =>
        {
            _closeWatchdog.Stop();
            if (IsVisible) CloseNow();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
    }

    /// <summary>打开启动台（Dock 以后的入口）：同时只许有一个。</summary>
    /// <summary>启动台当前是否开着（F4 用来做开关）。</summary>
    public static bool IsOpen => _open is not null;

    /// <summary>关掉当前打开的启动台（没有就什么也不做）。</summary>
    public static void CloseIfOpen() => _open?.Close();

    public static LaunchpadWindow Open()
    {
        if (_open is { } existing)
        {
            existing.Activate();
            return existing;
        }
        var window = new LaunchpadWindow();
        _open = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_open, window)) _open = null;
            OpenChanged?.Invoke(false);
        };
        OpenChanged?.Invoke(true);
        window.Start();
        return window;
    }

    /// <summary>
    /// <c>--launchpad</c> 的入口：只开启动台，不建 Dock、不动任务栏；窗口关掉进程就退出。
    /// 放在这个文件里，是为了让 Program.cs 里只多一条命令行分支。
    /// </summary>
    public static int RunStandalone()
    {
        using var mutex = new Mutex(true, @"Local\MacDock.Launchpad", out bool first);
        if (!first) return 0;
        return new LaunchpadApp().Run();
    }

    // ───────────────────────── 窗口与定位 ─────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        // 只设 TOOLWINDOW（不进 Alt+Tab / 任务栏），不要 NOACTIVATE：启动台要拿键盘。
        long ex = (long)GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (IntPtr)((ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW));
        // 挂在玻璃窗口下面：玻璃永远在内容之下，两个窗口一起进任务栏的同一个 z 序位置。
        new WindowInteropHelper(this).Owner = _glass.Handle;
        Place();
    }

    /// <summary>铺满整块屏幕（含 Dock 那条带），尺寸用物理像素给，免得跟着启动时的 DPI 走偏。</summary>
    RECT ScreenRect()
    {
        var bounds = _display.Bounds;
        // 全屏：从屏幕最顶到最底。Dock 在启动台打开时本来就收起（_launchpadOpen），
        // 不需要为它让位 —— 之前让开半截反而把 Dock 图标切在中间。
        return new RECT
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Right = bounds.Right,
            Bottom = bounds.Bottom,
        };
    }

    void Place()
    {
        if (_hwnd == IntPtr.Zero) return;
        // 铺满整块屏（ScreenRect 取显示器全边界），Dock 那条带也要盖住，
        // 否则启动台底下会露出一条没模糊的桌面。
        var rect = ScreenRect();
        SetWindowPos(_hwnd, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOACTIVATE);
    }

    /// <summary>
    /// 把玻璃和内容两扇窗都钉回置顶带最上面：启动台只靠这一下固定在最上层，
    /// 不改 Dock 的置顶状态（Dock 留在下面、不隐藏）。
    /// </summary>
    void PinTopmost()
    {
        if (_hwnd == IntPtr.Zero) return;
        Place();
        if (_glass.Handle != IntPtr.Zero)
            SetWindowPos(_glass.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        _shown = true;
        PinTopmost();
        AnimateIn();
        FocusSearch();
    }

    protected override void OnClosed(EventArgs e)
    {
        // 启动台一关，挂在它上面的右键菜单也要跟着走，
        // 否则桌面上会留一个点不掉的浮层（用户报的"启动台关了菜单还在"）。
        // 走 CloseAllOpen 而不是 _menu.Close()：它会把整棵树关掉并释放窗口（Close 只隐藏）。
        PopMenu.CloseAllOpen();
        _menu = null;
        _cancel.Cancel();
        _cancel.Dispose();
        _tiles.Clear();
        _grid.Children.Clear();
        _glass.Close(); // 全屏玻璃必须一起收走，否则桌面上留一块挡住的玻璃
        base.OnClosed(e);
    }

    /// <summary>Esc、启动、点空白处都走这里：先播完退场动画再真的关。</summary>
    public new void Close()
    {
        // 已经请求过关闭：说明上一次多半卡在退场动画上，直接硬关（这就是"关不掉"的根因）
        if (_closing)
        {
            _closeWatchdog.Stop();
            CloseNow();
            return;
        }
        _closing = true;
        _cancel.Cancel();
        if (!_shown)
        {
            CloseNow();
            return;
        }
        AnimateOut();
        _closeWatchdog.Start();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing)
        {
            e.Cancel = true; // Alt+F4 也走淡出，不要一下子把全屏窗口抽走
            Close();
            return;
        }
        base.OnClosing(e);
    }

    void CloseNow()
    {
        _closeWatchdog.Stop();
        base.Close();
    }

    static readonly CubicEase SmoothIn = new() { EasingMode = EasingMode.EaseOut };
    static readonly CubicEase SmoothOut = new() { EasingMode = EasingMode.EaseIn };

    void AnimateIn()
    {
        if (EntranceMs <= 0)
        {
            // 不做动画：直接把两层置为不透明（避免"先半透明再跳一下"的闪动）
            _root.BeginAnimation(OpacityProperty, null);
            _root.Opacity = 1;
            _glass.SetOpacity(1);
            return;
        }
        _root.Opacity = 0;
        _root.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(EntranceMs)) { EasingFunction = SmoothIn });
        _glass.Fade(0, 1, EntranceMs, SmoothIn);
    }

    void AnimateOut()
    {
        if (ExitMs <= 0)
        {
            CloseNow();
            return;
        }
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(ExitMs)) { EasingFunction = SmoothOut };
        fade.Completed += (_, _) => CloseNow();
        _root.BeginAnimation(OpacityProperty, fade);
        _glass.Fade(1, 0, ExitMs, SmoothOut);
    }

    /// <summary>后台重扫开始菜单：结果和缓存不同就替换并重绘；同时刷新缓存文件。</summary>
    async Task RefreshFromScanAsync(CancellationToken token)
    {
        try
        {
            var scanned = await Task.Run(LaunchpadModel.Scan, token);
            if (token.IsCancellationRequested || _closing) return;

            bool changed = scanned.Count != _all.Count
                           || scanned.Where((e, i) => i < _all.Count && (e.Name != _all[i].Name || e.Shortcut != _all[i].Shortcut)).Any();
            if (changed)
            {
                Log.Info($"Launchpad: refreshed from scan ({_all.Count} -> {scanned.Count})");
                // 把已有图标按 Shortcut 带过去：列表变了也不用先空一帧再补图。
                var previous = new Dictionary<string, LaunchpadEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var old in _all) previous[old.Shortcut] = old;
                foreach (var entry in scanned)
                {
                    if (entry.Icon is not null) continue;
                    if (previous.TryGetValue(entry.Shortcut, out var old) && old.Icon is not null)
                    {
                        entry.Icon = old.Icon;
                        entry.Target ??= old.Target;
                    }
                }
                _all = scanned;
                ApplyFilter();
                LoadIcons(token);
            }
            _ = Task.Run(() => LaunchpadModel.SaveCache(scanned), CancellationToken.None);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Refreshing the Launchpad from a fresh scan");
        }
    }

    void FocusSearch()
    {
        Activate();
        _search.Focus();
        Keyboard.Focus(_search);
    }

    // ───────────────────────── 扫描与加载 ─────────────────────────

    /// <summary>开始菜单只在后台线程读：一百多条快捷方式加上图标，放 UI 线程会白屏好几秒。</summary>
    async void Start()
    {
        var token = _cancel.Token;

        // 先复用上次已带图标的条目：首帧同步把图标填好，零空图；后台再刷新图标与扫描列表。
        var warm = LaunchpadModel.LoadWarm();
        if (warm is { Count: > 0 } && !token.IsCancellationRequested)
        {
            Log.Info($"Launchpad: showing {warm.Count} warm apps");
            _all = warm;
            _scanning = false;
            ApplyFilter();
            ShowLaunchpad();
            LoadIcons(token);
            _ = RefreshFromScanAsync(token);
            return;
        }

        // 没有热条目时退回上次的扫描结果（只有名字/快捷方式，图标随后后台补），再在后台重新扫一遍。
        var cached = LaunchpadModel.LoadCached();
        if (cached is not null && !token.IsCancellationRequested)
        {
            Log.Info($"Launchpad: showing {cached.Count} cached apps");
            _all = cached;
            _scanning = false;
            ApplyFilter();
            ShowLaunchpad();
            LoadIcons(token);
            _ = RefreshFromScanAsync(token);
            return;
        }

        try
        {
            _all = await Task.Run(LaunchpadModel.Scan, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the Start menu for the Launchpad");
        }
        if (token.IsCancellationRequested) return;

        _scanning = false;
        ApplyFilter();
        ShowLaunchpad();
        LoadIcons(token);
        var scannedOnce = _all;
        _ = Task.Run(() => LaunchpadModel.SaveCache(scannedOnce), CancellationToken.None);
    }

    /// <summary>玻璃先亮起来（DWM 亚克力在底下），内容窗口紧跟着带缩放进场。</summary>
    void ShowLaunchpad()
    {
        _openedAt = DateTime.UtcNow;
        // 先让 Dock 收起来，抓屏里才不会有 Dock 自己的影子。
        OpenChanged?.Invoke(true);

        try
        {
            var rect = ScreenRect();
            // 抓屏必须在两个窗口显示之前：窗口一上屏，抓到的就是启动台自己的半透明黑底，
            // 每开一次就黑一层 —— 深色下看起来就是一块黑板（macOS 是模糊壁纸透出来）。
            var capture = System.Diagnostics.Stopwatch.StartNew();
            try { _glass.SetBackdrop(ScreenFrost.Capture(rect, divisor: 4, blurRadius: 18)); }
            catch (Exception ex) { Log.Error(ex, "Preparing the launchpad backdrop"); }
            capture.Stop();
            _glass.Show();
            _glass.SetBounds(rect);
            _glass.FadeIn(EntranceMs);
            Show();
            // 显示后再钉一次置顶：启动台要固定在 Dock/其他置顶窗之上（用户要求）。
            PinTopmost();
            Log.Info($"Launchpad: window shown in {Environment.TickCount64 - _openStartTick}ms (backdrop {capture.ElapsedMilliseconds}ms, process {Environment.TickCount64 - _startedAt}ms)");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Showing the Launchpad");
            Close();
        }
    }

    async void LoadIcons(CancellationToken token)
    {
        var entries = _all;
        try
        {
            // 回调把值类型的 token 一起带进去：窗口关掉后 _cancel 会被 Dispose，
            // 后台线程再去读它就有 ObjectDisposedException 的风险（Token 属性会抛）。
            await Task.Run(() => LaunchpadModel.LoadIcons(entries, entry => IconReady(entry, token), token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Loading the Launchpad's icons");
        }
    }

    /// <summary>后台线程解出一个图标：只刷新它自己的格子，不重建整页。</summary>
    void IconReady(LaunchpadEntry entry, CancellationToken token)
    {
        if (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            foreach (var tile in _tiles)
                if (ReferenceEquals(tile.Entry, entry)) tile.SetIcon(entry.Icon);
        });
    }

    // ───────────────────────── 过滤、分页与高亮 ─────────────────────────

    int PageCount => (_results.Count + LaunchpadModel.PageSize - 1) / LaunchpadModel.PageSize;

    /// <summary>当前页里的第几格。</summary>
    int SelectedSlot => _selected - _page * LaunchpadModel.PageSize;

    void OnSearchChanged()
    {
        _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_scanning) return;
        ApplyFilter();
    }

    void ApplyFilter()
    {
        var query = _search.Text.Trim();
        _results = query.Length == 0 ? _all : _all.Where(entry => entry.Matches(query)).ToList();
        _selected = -1;   // 不预选：打开时不该有一个格子自己亮着
        ShowPage(0);
    }

    void ShowPage(int index)
    {
        _page = PageCount == 0 ? 0 : Math.Clamp(index, 0, PageCount - 1);
        _hoverSlot = -1;
        _grid.Children.Clear();
        _tiles.Clear();

        int start = _page * LaunchpadModel.PageSize;
        for (int slot = 0; slot < LaunchpadModel.PageSize && start + slot < _results.Count; slot++)
        {
            var tile = new TileView(this, _results[start + slot]);
            Grid.SetColumn(tile.Root, slot % LaunchpadModel.Columns);
            Grid.SetRow(tile.Root, slot / LaunchpadModel.Columns);
            _grid.Children.Add(tile.Root);
            _tiles.Add(tile);
        }

        _message.Text = _scanning ? Loc.T("Loading…") : Loc.T("No Results");
        _message.Visibility = _results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BuildDots();
        UpdateSelection();
    }

    void BuildDots()
    {
        int pages = PageCount;
        if (pages != _dotCount)
        {
            _dotCount = pages;
            _dots.Children.Clear();
            for (int i = 0; i < pages; i++)
            {
                var dot = new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Margin = new Thickness(4, 0, 4, 0),
                    Fill = _dotOff,
                    Tag = i,
                };
                dot.MouseLeftButtonUp += (sender, args) =>
                {
                    args.Handled = true;
                    Select((int)((Ellipse)sender).Tag * LaunchpadModel.PageSize);
                };
                _dots.Children.Add(dot);
            }
        }
        for (int i = 0; i < _dots.Children.Count; i++)
            if (_dots.Children[i] is Ellipse dot) dot.Fill = i == _page ? _dotOn : _dotOff;
        _dots.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed; // 只有一页时 mac 也不画点
    }

    void UpdateSelection()
    {
        for (int slot = 0; slot < _tiles.Count; slot++) _tiles[slot].Apply(slot == SelectedSlot, slot == _hoverSlot);
    }

    /// <summary>选中第 index 项（全量结果里的序号），需要时换页。</summary>
    void Select(int index)
    {
        if (_results.Count == 0) return;
        index = Math.Clamp(index, 0, _results.Count - 1);
        _selected = index;
        int page = index / LaunchpadModel.PageSize;
        if (page != _page) ShowPage(page);
        else UpdateSelection();
    }

    void Move(int delta) => Select(_selected < 0 ? 0 : _selected + delta);   // 未选中时任何方向键都落在第一格

    void TurnPage(int delta)
    {
        if (PageCount <= 1) return;
        int page = Math.Clamp(_page + delta, 0, PageCount - 1);
        if (_selected < 0)
        {
            // 滚轮/PageUp 只翻页，不建立选中：否则每滑一下就点亮第一格。
            ShowPage(page);
            return;
        }
        // 已经有选中项时，把它带到新页的第一格，方向键接着就能用。
        Select(page * LaunchpadModel.PageSize);
    }

    void SetHover(int slot)
    {
        if (_hoverSlot == slot) return;
        _hoverSlot = slot;
        UpdateSelection();
    }

    /// <summary>
    /// 取消高亮：右键那一下会把这一格标成"选中"当菜单上下文，而菜单是独立的分层窗口 ——
    /// 它盖在格子上时启动台收不到 MouseLeave，悬停底色也会留着。菜单一关就把两个都清掉，
    /// 否则屏幕上留下那块灰底（用户："阴影还是有问题"，2026-12-01）。
    /// </summary>
    void ClearHighlight()
    {
        if (_selected < 0 && _hoverSlot < 0) return;
        _selected = -1;
        _hoverSlot = -1;
        UpdateSelection();
    }

    void Launch(LaunchpadEntry entry)
    {
        if (_closing) return;
        LaunchpadModel.Launch(entry, _hwnd);
        Close(); // 启动后自动收起，和 mac 一样
    }

    /// <summary>
    /// 启动台里右键一个应用。
    ///
    /// 两件事分开：**在不在 Dock 里**（「在程序坞中保留」/「添加到拓展坞」）和**应用自己的设置**
    /// （图标样式、选择图标、登录时启动、以管理员运行，都存在 <see cref="DockConfig.AppOverrides"/>）。
    /// 改这些不会把应用固定进 Dock（用户："不是改变图标之后就必须保留在拓展坞"）；
    /// 渲染和启动时应用设置优先，所以启动台和 Dock 上同一个应用一致，也不用区分固定没固定。
    /// </summary>
    void ShowMenu(LaunchpadEntry entry)
    {
        // 统一的 macOS 风格弹窗（原来是 WPF ContextMenu，白底直角，和启动台完全不搭）
        var menu = new PopMenu();
        menu.Add(Loc.T("Open"), () => Launch(entry));
        if (entry.IsWebApp)
        {
            string webUrl = entry.WebUrl ?? entry.Shortcut;
            if (LaunchpadPins.IsWebAppInDock(webUrl))
                menu.Add("从拓展坞移除", () => { LaunchpadPins.UnpinWebAppFromDock(webUrl); FocusSearch(); });
            else
                menu.Add("添加到拓展坞", () => { LaunchpadPins.PinWebAppToDock(entry); FocusSearch(); });
            menu.Add("从启动台移除", () => RemoveFromLaunchpad(entry));
            _menu = menu;
            menu.Closed += () =>
            {
                _menu = null;
                ClearHighlight();
                if (!_closing) FocusSearch();
            };
            if (GetCursorPos(out var wp)) menu.Show(wp.X, wp.Y);
            return;
        }

        var config = DockConfig.LoadOrCreate();
        var pinned = PinnedEntries.Find(config, entry.Shortcut);
        var app = config.AppOverrideFor(entry.Shortcut);
        var options = menu.AddSubmenu(Loc.T("Options"));

        // 在不在 Dock 里：只有这一条管
        options.Add(Loc.T("Keep in Dock"), () =>
        {
            if (pinned is null) PinnedEntries.Pin([entry.Shortcut]);
            else PinnedEntries.Unpin(entry.Shortcut);
            RefreshIcon(entry);
        }, isChecked: pinned is not null);

        // 应用级的两个开关：跟固定没固定无关
        bool atStart = app?.OpenAtStart ?? pinned?.OpenAtStart ?? false;
        options.Add(Loc.T("Open at Login"), () =>
            AppOverrides.SetOpenAtStart(entry.Shortcut, !atStart), isChecked: atStart);
        bool admin = app?.RunAsAdmin ?? pinned?.RunAsAdmin ?? false;
        options.Add(Loc.T("Run as Administrator"), () =>
            AppOverrides.SetRunAsAdmin(entry.Shortcut, !admin),
            isChecked: admin, enabled: CanRunAsAdmin(entry));

        // 图标：也只写应用设置，只影响外观，不往 Dock 里塞条目
        options.Add("选择图标…", () => PickIcon(entry));
        if (!string.IsNullOrWhiteSpace(app?.IconPath ?? pinned?.IconPath))
            options.Add("恢复默认图标", () => SetIcon(entry, () => AppOverrides.SetPath(entry.Shortcut, null)));
        var style = options.AddSubmenu("图标样式");
        string? current = (app?.IconStyle ?? pinned?.IconStyle)?.Trim().ToLowerInvariant();
        style.Add("跟随默认", () => SetIcon(entry, () => AppOverrides.SetStyle(entry.Shortcut, null)),
            isChecked: string.IsNullOrEmpty(current) || current == "auto");
        style.Add("白色底板", () => SetIcon(entry, () => AppOverrides.SetStyle(entry.Shortcut, "white")),
            isChecked: current == "white");
        style.Add("深色底板", () => SetIcon(entry, () => AppOverrides.SetStyle(entry.Shortcut, "dark")),
            isChecked: current is "dark" or "black");
        style.Add("吸色填满", () => SetIcon(entry, () => AppOverrides.SetStyle(entry.Shortcut, "fill")),
            isChecked: current == "fill");
        style.Add("保持原样", () => SetIcon(entry, () => AppOverrides.SetStyle(entry.Shortcut, "raw")),
            isChecked: current == "raw");

        // 已经在 Dock 里就不再重复给"添加"入口（同一条加两次没有意义）
        if (pinned is null) menu.Add("添加到拓展坞", () =>
        {
            PinnedEntries.Pin([entry.Shortcut]);
            FocusSearch();
        });
        // 手动加入启动台的条目可以移除（开始菜单扫描出来的不提供，免得删了快捷方式才知道）
        if (entry.IsCustom) menu.Add("从启动台移除", () => RemoveFromLaunchpad(entry));
        // 打包应用没有磁盘上的文件可选中，这一条对它没有意义
        if (!entry.IsShellItem) menu.Add(Loc.T("Show in File Explorer"), () => LaunchpadModel.Reveal(entry));

        _menu = menu;
        // 菜单关掉后：高亮的灰底跟着走，键盘回到搜索框（窗口正在关时不要再 Activate 抢前台）
        menu.Closed += () =>
        {
            _menu = null;
            ClearHighlight();
            if (!_closing) FocusSearch();
        };
        if (GetCursorPos(out var p)) menu.Show(p.X, p.Y);
    }

    /// <summary>
    /// 这个应用能不能以管理员身份启动 —— 和 <see cref="Launcher.CanRunAsAdmin"/> 同一套判据：
    /// 只有落到磁盘上的程序/快捷方式能走 runas，Store / MSIX 打包应用（shell:AppsFolder…）不行。
    /// </summary>
    static bool CanRunAsAdmin(LaunchpadEntry entry)
    {
        var target = Environment.ExpandEnvironmentVariables(entry.Target ?? entry.Shortcut);
        return System.IO.File.Exists(target)
               || entry.Shortcut.Contains("Microsoft.WindowsTerminal", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>移除手动加入启动台的一条（只删配置里的手动条目，不碰开始菜单、不碰 Dock 固定项）。</summary>
    void RemoveFromLaunchpad(LaunchpadEntry entry)
    {
        if (entry.IsWebApp)
        {
            string url = entry.WebUrl ?? entry.Shortcut;
            if (!LaunchpadPins.RemoveWebApp(url)) return;
            _all.RemoveAll(e => e.IsWebApp && WebApps.SameUrl(e.WebUrl, url));
            ApplyFilter();
            return;
        }
        if (!LaunchpadPins.Unpin(entry.Shortcut)) return;
        _all.RemoveAll(e => e.IsCustom && LaunchpadPins.SameEntry(e, entry.Shortcut));
        ApplyFilter();
    }

    /// <summary>改图标：先落配置，再把启动台自己的这一格重画（不重画的话菜单关掉后图标纹丝不动）。</summary>
    void SetIcon(LaunchpadEntry entry, Action apply)
    {
        apply();
        RefreshIcon(entry);
    }

    /// <summary>后台重解这一条的图标，解完在 UI 线程替换格子里的图。</summary>
    void RefreshIcon(LaunchpadEntry entry)
    {
        var token = _cancel.Token;
        // 留一条日志：用户报"点了图标没变"时，先看这行有没有出现
        Log.Info($"Launchpad: refreshing the icon of {entry.Name}");
        _ = Task.Run(() =>
        {
            LaunchpadModel.ReloadIcon(entry);   // 内部已 try/catch，失败只记日志
            IconReady(entry, token);
        });
    }

    /// <summary>给这条应用换个自定义图标文件（只改图标，不把它固定进 Dock）。</summary>
    void PickIcon(LaunchpadEntry entry)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择图标",
            Filter = "图标文件|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe;*.dll|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;
        SetIcon(entry, () => AppOverrides.SetPath(entry.Shortcut, dlg.FileName));
    }

    PopMenu? _menu;

    /// <summary>
    /// 启动台里点任何地方（空白处、别的图标、右键）都先收掉右键菜单。
    ///
    /// 菜单是独立的分层窗口，点启动台不会经过它 —— 以前只有守护线程发现"指针离开菜单树"（3 拍 ≈120 ms）
    /// 才收，指针停在空白处时更像"点了没反应"（用户："右键菜单消失不及时"）。
    /// 点菜单自己的条目时事件不会到这里，所以不会误关刚点的那一层。
    /// </summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (_menu is not null) PopMenu.CloseAllOpen();
    }

    // ───────────────────────── 输入 ─────────────────────────

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Left:
                Move(-1);
                break;
            case Key.Right:
                Move(1);
                break;
            case Key.Up:
                Move(-LaunchpadModel.Columns);
                break;
            case Key.Down:
                Move(LaunchpadModel.Columns);
                break;
            case Key.PageUp:
                TurnPage(-1);
                break;
            case Key.PageDown:
                TurnPage(1);
                break;
            case Key.Enter:
                if (_results.Count > 0 && _selected >= 0) Launch(_results[_selected]);
                break;
            default:
                return; // 其余按键（包括退格）留给搜索框
        }
        e.Handled = true;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (e.Delta == 0) return;
        _wheel += e.Delta;
        // 触控板一次滚一格只走 10~30：攒够一格滚轮（120）再翻页，否则会连着翻好几页
        if (Math.Abs(_wheel) >= 120)
        {
            TurnPage(_wheel < 0 ? 1 : -1);
            _wheel = 0;
        }
        e.Handled = true;
    }


    static SolidColorBrush Frozen(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    // ───────────────────────── 一格图标 ─────────────────────────

    /// <summary>一个应用：图标、名称、悬停/选中高亮，以及左键启动、右键菜单。</summary>
    sealed class TileView
    {
        readonly LaunchpadWindow _owner;
        readonly Image _icon;
        readonly SquircleSurface _bubble;
        readonly TextBlock _label;

        public TileView(LaunchpadWindow owner, LaunchpadEntry entry)
        {
            _owner = owner;
            Entry = entry;

            _icon = new Image
            {
                Source = entry.Icon,
                Width = IconSize,
                Height = IconSize,
                Stretch = Stretch.Uniform,
            };
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);

            _label = new TextBlock
            {
                Text = entry.Name,
                Foreground = owner._text,
                FontFamily = Font,
                FontSize = 14,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = CellWidth - 24,
                MaxHeight = 48, // 两行 13 DIU 的正文，留出下伸部（不然 "Tools" 会被切掉半截）
                VerticalAlignment = VerticalAlignment.Center,
            };
            TextOptions.SetTextFormattingMode(_label, TextFormattingMode.Display);
            // 不再给每个标签加 DropShadowEffect：28 个/页 × 软件光栅化，翻页时最贵的一笔。

            _bubble = new SquircleSurface
            {
                Child = _label,
                Radius = 7,
                Padding = new Thickness(7, 2, 7, 3),
                Margin = new Thickness(0, 7, 0, 0),
                Background = Brushes.Transparent,
                // 名字区固定成两行的高度：单行名字的格子如果只按自身高度居中，图标会被顶高一截
                // （用户截图里 "LibreTV - 免费在线视频搜索与观看平台" 那一格比邻居高）。
                // 定高之后所有格子的"图标 + 名字"总高一致，图标自然对齐在同一条线上。
                MinHeight = 48,
            };

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(_icon);
            stack.Children.Add(_bubble);

            Root = new SquircleSurface
            {
                Child = stack,
                Radius = 14,
                Padding = new Thickness(6),
                Margin = new Thickness(3),
                BorderThickness = new Thickness(1), // 常驻 1px：选中时不会因为加边框把图标挤动
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                };
            Root.MouseEnter += (_, _) => owner.SetHover(Slot);
            Root.MouseLeave += (_, _) => owner.SetHover(-1);
            Root.MouseLeftButtonDown += (_, args) => args.Handled = true;
            Root.MouseLeftButtonUp += (_, args) =>
            {
                args.Handled = true;
                owner.Select(owner._page * LaunchpadModel.PageSize + Slot);
                owner.Launch(entry);
            };
            Root.MouseRightButtonUp += (_, args) =>
            {
                args.Handled = true;
                owner.Select(owner._page * LaunchpadModel.PageSize + Slot);
                owner.ShowMenu(entry);
            };
        }

        public LaunchpadEntry Entry { get; }

        public SquircleSurface Root { get; }

        int Slot => (int)(Grid.GetColumn(Root) + Grid.GetRow(Root) * LaunchpadModel.Columns);

        public void SetIcon(ImageSource? icon)
        {
            if (icon is not null) _icon.Source = icon;
        }

        /// <summary>
        /// 只画一层极淡的底（选中比悬停稍亮）+ 极细描边，名字始终是纯文字 —— macOS 的启动台没有
        /// "名字药丸"，那玩意儿压在图标下面既挡邻居又显脏。
        /// </summary>
        public void Apply(bool selected, bool hovered)
        {
            Root.Background = selected ? _owner._tileSelected : hovered ? _owner._tileHover : Brushes.Transparent;
            Root.BorderBrush = selected ? _owner._tileOutline : Brushes.Transparent;
            _bubble.Background = Brushes.Transparent;
            _label.Foreground = _owner._text;
        }
    }
}

/// <summary>
/// 启动台底下那块磨砂：打开前抓一帧屏幕、缩小模糊一次当成壁纸（<see cref="ScreenFrost"/>），
/// 上面盖一层 <see cref="GlassStyle.LaunchpadVeil"/> 的着色，把壁纸压暗/提亮到图标名字读得清的程度。
/// 淡入淡出动画的是这一整层的透明度（壁纸和着色一起淡，只淡着色会闪）。
/// </summary>
internal sealed class LaunchpadGlass : AcrylicWindow   // 只用它的分层窗口骨架，不用 DWM 模糊
{
    /// <summary>真透明：不要 DWM 的 mica/acrylic 材料（在这台机器上它是一块不透明灰板）。</summary>
    protected override bool UseSystemBackdrop => false;

    readonly Border _tint;
    readonly Image _veil = new() { Stretch = Stretch.Fill };
    readonly Grid _layers = new() { ClipToBounds = true };

    public LaunchpadGlass() : base(rounded: false)
    {
        Title = "MacDock Launchpad Glass";
        // 打开前抓的一张屏幕 + 模糊一次（macOS 那种 vibrancy）：背后是真实桌面，零持续开销。
        _tint = new Border();
        _layers.Children.Add(_veil);
        _layers.Children.Add(_tint);
        Content = _layers;
    }

    /// <summary>设置"打开前那一帧屏幕"的模糊版；null 表示没抓到，退回纯半透明。</summary>
    public void SetBackdrop(ImageSource? blurred)
    {
        _veil.Source = blurred;
        _veil.Visibility = blurred is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // 壁纸磨砂：系统模糊在这版 Windows 上几乎不透明，启动台若把桌面彻底盖死就失去了 macOS 的层次感。
        // 不用系统的 accent 模糊：这台 Win11 上它渲染成一块不透明的灰板（就是"浅色启动台很丑"的根因）。
        // 启动台本身就是分层窗口，靠 tint 的真透明即可。
    }

    public override void ApplyTheme()
    {
        ApplyGlassTheme(DWMWA_COLOR_NONE);
        var brush = new SolidColorBrush(GlassStyle.LaunchpadVeil(Theme.IsDark));
        brush.Freeze();
        _tint.Background = brush;
    }

    public void FadeIn(int ms) => Fade(0, 1, ms);

    /// <summary>Fades the whole glass, wallpaper layer included: cross-fading only the tint would flash.</summary>
    public void Fade(double from, double to, int ms) => Fade(from, to, ms, new QuadraticEase { EasingMode = EasingMode.EaseOut });

    /// <summary>带缓动的淡入淡出（内容窗口用同一组参数，两层完全同步）。</summary>
    /// <summary>不做动画，直接把不透明度设成某个值。</summary>
    public void SetOpacity(double value)
    {
        _layers.BeginAnimation(OpacityProperty, null);
        _layers.Opacity = value;
    }

    public void Fade(double from, double to, int ms, System.Windows.Media.Animation.IEasingFunction ease)
    {
        _layers.BeginAnimation(OpacityProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = ease,
        });
    }
}


/// <summary>
/// <c>--launchpad</c> 的进程外壳：只为一个窗口起一个 Application，窗口关掉进程就退出；
/// 语言跟配置走，启动台里的文字才会和别人做好的中文表一致。
/// </summary>
internal sealed class LaunchpadApp : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled exception");
            args.Handled = true;
        };
        Theme.Refresh();
        Theme.SetMode(DockConfig.LoadOrCreate().Settings.Theme);
        Loc.Init(DockConfig.LoadOrCreate().Settings.Language);
        Log.Info("Launchpad opened from the command line");
        MainWindow = LaunchpadWindow.Open();
    }
}

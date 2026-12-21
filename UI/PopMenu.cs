using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// 自绘的弹出菜单（Dock、启动台共用）。
///
/// 为什么不用 WPF 的 ContextMenu：它的模板在这套"分层 + 不激活"的窗口上不绘制，
/// 而默认外观又是 Windows 那套白底直角菜单，跟 macOS 风格的 Dock 完全不搭。
/// 这里自己画：分层窗口 + 圆角玻璃卡片 + 1px 描边 + 圆角高亮，弹出时淡入 90ms。
///
/// 交互与系统菜单一致：点外面关、Esc 关、悬停出子菜单、点条目执行后关闭。
/// </summary>
internal sealed class PopMenu : IDisposable
{
    const double MaxWidth = 340;

    readonly Window _window = new()
    {
        WindowStyle = WindowStyle.None,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        ShowInTaskbar = false,
        ShowActivated = false,
        ResizeMode = ResizeMode.NoResize,
        Topmost = true,
        SizeToContent = SizeToContent.WidthAndHeight,
        Title = "MacDock Menu",
    };

    readonly SquircleSurface _card;
    readonly StackPanel _rows = new();
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(40) };

    PopMenu? _parent;

    /// <summary>直接子菜单（自动收起时要连它们一起算命中区）。</summary>
    readonly List<PopMenu> _children = [];

    /// <summary>这个子菜单是从哪一行弹出来的：指针还停在那行上时不该收（<c>null</c> 表示根菜单）。</summary>
    SquircleSurface? _ownerRow;

    /// <summary>指针进过菜单没有：刚弹出时指针还没移过来，不能立刻判"离开"（历史上误判过"弹出即消失"）。</summary>
    bool _pointerWasInside;

    /// <summary>连续多少次心跳判定指针在菜单树外（40ms/次，3 次≈120ms，够从父菜单斜着挪进子菜单）。</summary>
    int _outsideTicks;

    static readonly List<PopMenu> Open = [];

    /// <summary>钩子要用的只读视图。</summary>
    internal static IReadOnlyList<PopMenu> OpenMenus => Open;

    /// <summary>菜单窗口的句柄（用于判断点击是否落在菜单内）。</summary>
    internal IntPtr WindowHandle => new System.Windows.Interop.WindowInteropHelper(_window).Handle;

    /// <summary>关掉所有打开的弹出菜单（Dock/启动台被点击时调用）。</summary>
    internal static void CloseAllOpen()
    {
        foreach (var menu in Open.ToList()) menu.CloseAll("dock clicked");
        if (Open.Count == 0) MenuWatchdog.StopIfIdle();
    }

    public PopMenu()
    {
        bool dark = Theme.IsDark;
        _card = new SquircleSurface
        {
            Radius = 12,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Background = Frozen(dark ? Color.FromArgb(0xF0, 0x18, 0x18, 0x1C) : Color.FromArgb(0xF2, 0xF7, 0xF7, 0xFA)),
            BorderBrush = Frozen(dark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00)),
            Child = new Grid
            {
                Children =
                {
                    _rows,
                    new Border      // 上缘内侧高光：一条 1px 的亮线，玻璃感就靠它
                    {
                        Height = 1,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(8, 1, 8, 0),
                        Background = Frozen(dark ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                        IsHitTestVisible = false,
                    },
                },
            },
        };
        _window.Content = _card;
        // 不用 MouseLeave 关菜单：WPF 会在窗口刚显示、指针还不在这块时发一次，菜单会自己秒关。
        _watch.Tick += (_, _) => Watch();
    }

    /// <summary>
    /// 宽松排版：行更高、图标更大、左右留白更多（对齐 Windows 11 的电源菜单）。
    /// Dock 的右键菜单保持紧凑，只有系统菜单打开它。
    /// </summary>
    public bool Airy { get; set; }

    public event Action? Closed;

    public bool IsOpen => _window.IsVisible;

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static Brush HoverBrush => Theme.IsDark ? Frozen(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)) : Frozen(Color.FromArgb(0x1C, 0x00, 0x00, 0x00));

    // ── 构建 ──────────────────────────────────────────────────────────────
    public void Add(string header, Action action, bool isChecked = false, bool enabled = true, string? gesture = null, string? glyph = null)
    {
        var row = Row(header, isChecked, enabled, gesture, glyph, out _);
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!enabled) return;
            CloseAll("item clicked");
            action();
        };
        // 移到普通条目上：本菜单里已展开的子菜单立刻收起。
        // 原来这里是 `if (leaf) child?.Close(...)`，而普通条目的 child 恒为 null ——
        // 条件写反，实际一次也没关过，只能等 WatchChildren 的 4 拍兜底。
        // 禁用项也要挂：指针停在灰色条目上同样算"离开了子菜单那一行"。
        row.MouseEnter += (_, _) => CloseSubmenus("hovered another row");
        _rows.Children.Add(row);
    }

    public void AddSeparator()
    {
        if (_rows.Children.Count > 0 && _rows.Children[^1] is Border { Tag: "sep" }) return;
        var line = new Border
        {
            Height = 1,
            Margin = new Thickness(9, 5, 9, 5),
            Background = Frozen(Theme.IsDark ? Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00)),
            Tag = "sep",
        };
        _rows.Children.Add(line);
    }

    public void AddHeader(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = Typo.Ui,
            FontSize = 11,
            Margin = new Thickness(12, 6, 12, 3),
            Foreground = Frozen(Theme.IsDark ? Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x8C, 0x00, 0x00, 0x00)),
        };
        Typo.Crisp(block);
        _rows.Children.Add(block);
    }

    public PopMenu AddSubmenu(string header)
    {
        var child = new PopMenu { _parent = this };
        child._ownerRow = null;
        _children.Add(child);

        var row = Row(header, false, true, null, null, out var chevron);
        child._ownerRow = row;
        chevron.Visibility = Visibility.Visible;
        row.MouseEnter += (_, _) =>
        {
            // 悬停到另一个带子菜单的行：先把**其它**子菜单整棵收掉（含它自己的孙子）。
            // 只关"叶子行上的子菜单"是不够的 —— 兄弟子菜单会同时挂在屏幕上（2026-11-29 实测：
            // 选项 + 图标样式 两个面板并排）。用 CloseTree 而不是 CloseAll，否则会把父菜单一起关掉。
            foreach (var other in _children.ToList())
                if (!ReferenceEquals(other, child)) CloseTree(other, "hovered another row");
            child.ShowBeside(this, row);
        };

        _rows.Children.Add(row);
        return child;
    }

    SquircleSurface Row(string header, bool isChecked, bool enabled, string? gesture, string? glyph, out TextBlock chevron)
    {
        var grid = new Grid { Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });

        // 有 glyph 就用 Windows 自己的图标字形（Segoe Fluent Icons），否则回落到对勾
        var check = new TextBlock
        {
            Text = glyph ?? "\u2713",
            FontFamily = glyph is null ? Typo.Ui : new FontFamily("Segoe Fluent Icons"),
            FontSize = glyph is null ? 12 : 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = (glyph is not null || isChecked) ? Visibility.Visible : Visibility.Hidden,
            Foreground = Frozen(Theme.IsDark ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x1D, 0x1D, 0x20)),
        };
        Typo.Crisp(check);
        Grid.SetColumn(check, 0);

        var label = new TextBlock
        {
            Text = header,
            FontFamily = Typo.Ui,
            FontSize = 13,
            Margin = new Thickness(Airy ? 12 : 0, 0, 0, 0),   // 只有"图标↔文字"的间距变大
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Frozen(Theme.IsDark ? Color.FromArgb(0xF2, 0xF2, 0xF5, 0xFF) : Color.FromArgb(0xFF, 0x1D, 0x1D, 0x20)),
            MaxWidth = MaxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Typo.Crisp(label);
        Grid.SetColumn(label, 1);

        var hint = new TextBlock
        {
            Text = gesture ?? "",
            FontFamily = Typo.Ui,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 0, 0, 0),
            Foreground = Frozen(Theme.IsDark ? Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x80, 0x00, 0x00, 0x00)),
        };
        Typo.Crisp(hint);
        Grid.SetColumn(hint, 2);

        chevron = new TextBlock
        {
            Text = "\u203A",
            FontFamily = Typo.Ui,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = Visibility.Collapsed,
            Foreground = Frozen(Theme.IsDark ? Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xA0, 0x00, 0x00, 0x00)),
        };
        Typo.Crisp(chevron);
        Grid.SetColumn(chevron, 3);

        grid.Children.Add(check);
        grid.Children.Add(label);
        grid.Children.Add(hint);
        grid.Children.Add(chevron);

        var row = new SquircleSurface
        {
            Child = grid,
            Radius = 6,
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 4, 10, 4),
            Margin = new Thickness(1, 0, 1, 0),
            Opacity = enabled ? 1 : 0.42,
            MinWidth = 200,
        };
        if (enabled)
        {
            row.MouseEnter += (_, _) => row.Background = HoverBrush;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        }
        return row;
    }

    /// <summary>收起本菜单的所有子菜单（不含自己），用于"指针移到普通条目上"。</summary>
    void CloseSubmenus(string reason)
    {
        foreach (var child in _children.ToList())
            if (child._window.IsVisible) CloseTree(child, reason);
    }

    // ── 显示 / 关闭 ───────────────────────────────────────────────────────
    /// <summary>
    /// 在屏幕坐标处弹出（自动夹在工作区内）。
    /// <paramref name="flipAnchorLeft"/> 是"右边放不下、翻到左侧"时用的锚点（屏幕像素）：
    /// 子菜单传父菜单的左边界，翻过去后落在父菜单左边，而不是盖在父菜单上。
    /// </summary>
    public void Show(int x, int y, int avoidTop = int.MinValue, int flipAnchorLeft = int.MinValue, int avoidBottom = int.MinValue)
    {
        // 子菜单收起后还会复用同一个实例再弹：不清掉上一轮的"指针进来过 / 在外计数"，
        // 新菜单会带着旧状态开场，第一拍就可能被判成"指针离开"。
        _pointerWasInside = false;
        _outsideTicks = 0;
        Log.Info($"PopMenu: opened at {x},{y}");
        _window.Show();
        _window.UpdateLayout();

        var work = Displays.FromPoint(new POINT { X = x, Y = y }).Work;
        double scale = _window.PresentationSource()?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double w = _card.ActualWidth * scale, h = _card.ActualHeight * scale;

        // 右下角优先；右边/下边不够就翻到左侧/上方（macOS 也是这样）
        int left = x + 4, top = y + 4;
        if (left + w > work.Right - 6) left = (int)((flipAnchorLeft != int.MinValue ? flipAnchorLeft : x) - w - 2);
        if (top + h > work.Bottom - 6) top = (int)(work.Bottom - h - 6);
        if (top < work.Top + 6) top = work.Top + 6;
        // avoidTop / avoidBottom：Dock 贴在屏幕顶部/底部时，菜单不能压住 Dock（否则会盖掉图标）
        if (avoidTop != int.MinValue && top < avoidTop) top = avoidTop;
        if (avoidBottom != int.MinValue && top + h > avoidBottom) top = (int)Math.Max(work.Top + 6, avoidBottom - h);
        if (left < work.Left + 6) left = work.Left + 6;

        NativeMethods.SetWindowPos(_window.Handle(), HWND_TOPMOST, left, top, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE | 0x0040 /* SWP_SHOWWINDOW */);

        _window.Opacity = 0;
        _window.BeginAnimation(UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(90)));
        if (!Open.Contains(this)) Open.Add(this);
        MenuWatchdog.Start();
        _watch.Start();
    }

    void ShowBeside(PopMenu parent, SquircleSurface row)
    {
        if (_window.IsVisible) return;
        var origin = row.PointToScreen(new Point(row.ActualWidth, 0));
        double parentLeft = parent._window.PointToScreen(new Point(0, 0)).X;
        // Show() 自己会右移/下移 4px：这里减回来，让子菜单贴住行的右缘、和行的顶边齐平
        //（原来传 +6，加上 Show 的 +4 实际下移了 10px）。右边放不下时以父菜单左边界翻转。
        Show((int)origin.X - 4, (int)origin.Y - 4, flipAnchorLeft: (int)parentLeft);
    }

    public void Close(string? reason = null)
    {
        if (_window.IsVisible) Log.Info($"PopMenu: closed ({_window.ActualWidth:0}x{_window.ActualHeight:0}){(reason is null ? "" : " - " + reason)}");
        // 先记账再判断可见性：窗口已经不可见时也要把菜单从 Open 里摘掉，
        // 否则低级鼠标钩子会一直挂着（全系统鼠标输入都要等我们的 UI 线程 → 别的软件像卡死）。
        bool wasOpen = Open.Remove(this);
        if (Open.Count == 0) MenuWatchdog.StopIfIdle();
        if (!_window.IsVisible) return;
        _watch.Stop();
        // 分层窗口直接 Hide() 之后，DWM 会留着上一帧（用户看到的是"菜单和它那圈阴影一起挂在屏幕上"）。
        // 先把淡入动画摘掉、透明度打到 0，让这一帧本身就是空的，再隐藏。
        _window.BeginAnimation(UIElement.OpacityProperty, null);
        _window.Opacity = 0;
        _window.Hide();
        Closed?.Invoke();
        _ = wasOpen;
    }

    /// <summary>
    /// 关掉整棵树：所有祖先 + 自己 + **所有子菜单**，然后释放这些窗口。
    /// 原来只关祖先和自己，父菜单走了子菜单还挂在屏幕上（用户："没消失"，2026-11-29）。
    /// </summary>
    void CloseAll(string? reason = null)
    {
        var root = this;
        while (root._parent is not null) root = root._parent;
        CloseTree(root, reason);
        DisposeTree(root);
    }

    static void CloseTree(PopMenu menu, string? reason)
    {
        foreach (var child in menu._children.ToList()) CloseTree(child, reason);
        menu.Close(reason);
    }

    /// <summary>
    /// 整棵树关完后释放窗口。每次弹出都是新 new 的实例（Dock 右键 / 启动台右键），
    /// 以前 Dispose 从未被调用，每弹一次就永久残留 1~3 个 WPF Window 与 HWND，直到进程退出。
    /// </summary>
    static void DisposeTree(PopMenu menu)
    {
        foreach (var child in menu._children.ToList()) DisposeTree(child);
        menu.Dispose();
    }

    void Watch()
    {
        try { WatchCore(); }
        catch (Exception ex) { Log.Error(ex, "PopMenu watchdog"); }   // 定时器里不许抛，抛了上层收不到
    }

    void WatchCore()
    {
        if (!_window.IsVisible) { _watch.Stop(); return; }
        if ((GetAsyncKeyState(0x1B /* VK_ESCAPE */) & 0x8000) != 0) { CloseAll("esc"); return; }

        // 每一层都盯自己的下一层：子菜单的子菜单也要跟着它那一行走（不能只有根菜单在管）。
        // "整棵树都离开才关"只在根菜单做，否则父子各判一次会互相打架。
        if (_parent is null)
        {
            bool inside = IsPointerInsideTree();
            if (inside)
            {
                if (!_pointerWasInside) Log.Info($"PopMenu: pointer entered the menu tree ({DescribeTree()})");
                _pointerWasInside = true;
                _outsideTicks = 0;
            }
            else if (_pointerWasInside)
            {
                // 2 拍（≈80 ms）：指针确实离开整棵菜单树了。原来 3 拍，用户嫌"菜单消失不及时"
                // （子菜单那一路仍保留 4 拍，斜着挪进子菜单不能被误关）。
                if (++_outsideTicks >= 2)
                {
                    _outsideTicks = 0;
                    Log.Info($"PopMenu: pointer left the menu tree ({DescribeTree()})");
                    CloseAll("pointer left");
                    return;
                }
            }
        }

        WatchChildren();
    }

    /// <summary>
    /// 每个子菜单自己看守自己那一块：指针离开它（也没进它自己的子菜单）、并且不在它挂靠的那一行上，
    /// 就把它（连同它的子孙）收掉。用户要的是"鼠标离开那个选项，子菜单就关"——
    /// 只按"整棵树"判会让子菜单在父菜单里晃着也一直挂着（2026-11-29 用户澄清）。
    /// </summary>
    void WatchChildren()
    {
        if (_children.Count == 0) return;
        if (!GetCursorPos(out var p)) return;
        foreach (var child in _children.ToList())
        {
            if (!child._window.IsVisible) continue;
            bool onOwnerRow = child._ownerRow?.IsMouseOver ?? false;
            if (onOwnerRow || ContainsPoint(child, p)) { child._outsideTicks = 0; continue; }
            if (++child._outsideTicks >= 4)          // ~160ms：够指针从行里斜着挪进子菜单
            {
                child._outsideTicks = 0;
                Log.Info($"PopMenu: left the row, closing its submenu ({DescribeTree()})");
                CloseTree(child, "left the row");
            }
        }
    }

    /// <summary>诊断用：指针位置 + 这棵树里每个可见菜单的屏幕矩形。</summary>
    string DescribeTree()
    {
        var parts = new List<string>();
        if (GetCursorPos(out var p)) parts.Add($"cursor=({p.X},{p.Y})");
        else parts.Add("cursor=(?)");
        AppendRects(this, parts);
        return string.Join(" ", parts);
    }

    static void AppendRects(PopMenu menu, List<string> parts)
    {
        if (menu._window.IsVisible)
        {
            var o = menu._window.PointToScreen(new Point(0, 0));
            double scale = Dpi(menu._window);
            parts.Add($"[{menu._window.ActualWidth * scale:0}x{menu._window.ActualHeight * scale:0} at {o.X:0},{o.Y:0}{(menu._parent is null ? " root" : "")}]");
        }
        foreach (var child in menu._children) AppendRects(child, parts);
    }

    /// <summary>指针是否在"这棵菜单树"里（自己 + 所有子孙，子菜单开着时父菜单也算在里面）。</summary>
    bool IsPointerInsideTree()
    {
        if (!GetCursorPos(out var p)) return true;   // 拿不到指针位置就当在里面，宁可不关
        return ContainsPoint(this, p);
    }

    static bool ContainsPoint(PopMenu menu, POINT p)
    {
        if (menu.HitTest(p)) return true;
        foreach (var child in menu._children) if (ContainsPoint(child, p)) return true;
        return false;
    }

    /// <summary>点是否落在本菜单窗口里（按 DPI 换算成物理像素）。</summary>
    bool HitTest(POINT p)
    {
        if (!_window.IsVisible) return false;
        var origin = _window.PointToScreen(new Point(0, 0));
        double scale = Dpi(_window);
        return p.X >= origin.X && p.X <= origin.X + _window.ActualWidth * scale
            && p.Y >= origin.Y && p.Y <= origin.Y + _window.ActualHeight * scale;
    }

    static double Dpi(Window w) => w.PresentationSource()?.CompositionTarget?.TransformToDevice.M11 ?? 1;

    bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;   // CloseAll 可能对同一棵树调用多次（Open 里每个菜单都会走一遍）
        _disposed = true;
        _watch.Stop();
        try
        {
            // 从未 Show 过的子菜单没有 HWND（WPF 在显示时才建），Close 也没有可释放的东西。
            if (_window.IsLoaded) _window.Close();
        }
        catch (Exception ex)
        {
            // 释放路径失败不该把关闭流程带崩，但也不能静默
            Log.Error(ex, "Disposing a popup menu");
        }
    }
}

internal static class WindowExtensions
{
    public static PresentationSource? PresentationSource(this Window window) =>
        System.Windows.PresentationSource.FromVisual(window);

    public static IntPtr Handle(this Window window) =>
        new System.Windows.Interop.WindowInteropHelper(window).Handle;
}

/// <summary>
/// 菜单开着时的"点外面就关"观察器：只用 GetAsyncKeyState **读**按键状态，不挂钩子，
/// 不参与系统输入链（原来的 WH_MOUSE_LL 会把全系统鼠标输入串到我们的 UI 线程上）。
/// 没菜单时定时器停掉，零开销。
/// </summary>
internal static class MenuWatchdog
{
    const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetCursorPos(out POINT point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int L, T, R, B; }

    static System.Windows.Threading.DispatcherTimer? _timer;
    static bool _wasDown;

    public static void Start()
    {
        if (_timer is not null) return;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public static void StopIfIdle()
    {
        if (_timer is null || PopMenu.OpenMenus.Count > 0) return;
        _timer.Stop();
        _timer = null;
    }

    static void Tick()
    {
        try
        {
            if (PopMenu.OpenMenus.Count == 0) { StopIfIdle(); return; }

            bool down = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
                        || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0
                        || (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;

            // 只在"按下"的那一刻判断一次，按住不放不会反复触发
            if (down && !_wasDown && !OverAnyMenu())
                PopMenu.CloseAllOpen();
            _wasDown = down;
        }
        catch (Exception)
        {
            // 定时器里不许抛
        }
    }

    static bool OverAnyMenu()
    {
        if (!GetCursorPos(out var p)) return false;
        foreach (var menu in PopMenu.OpenMenus)
        {
            var hwnd = menu.WindowHandle;
            if (hwnd == IntPtr.Zero) continue;
            if (!GetWindowRect(hwnd, out var r)) continue;
            if (p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B) return true;
        }
        return false;
    }
}

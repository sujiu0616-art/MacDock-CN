using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// Transparent, click-through strip along the screen edge that draws the icons, the labels and
/// the running dots, owns the magnification / auto-hide / bounce animations and drives the
/// backdrop plate. Only the dock area is hit-testable; elsewhere clicks fall through.
/// </summary>
internal sealed class DockWindow : Window
{
    const double RevealDelayMs = 150;
    // Dock 停留保护：原 350ms + 0.25s + 0.6s - 0.4s - 0.2s = 600ms，指针离开 Dock/岛后保持停留再开始收起（用户 2026-12-20 指定）。
    const double HideDelayMs = 600;
    const int EdgeRevealIdleMs = 4000;   // 仅桌面常驻：碰边缘临时呼出后，指针 4 秒没动就自动置回底层
    // Smooth physical companion to the island's springs. Reveal stays edge-responsive; retract is
    // critically damped and 0.25s slower than the old 0.45s so it stays in step with the expanded
    // island card collapsing to compact while the Dock retracts (user 2026-12-20: "dock收起也是慢0.25s").
    const double RevealResponse = 0.22;
    const double RetractResponse = 0.70;
    const double HideEpsilon = 0.0015;

    // 不是 readonly：ReloadPinned 会把整份配置换成刚从磁盘读到的那份（add-to-dock 等外部写入后要重读）
    DockConfig _config;
    readonly BackdropWindow _backdrop;
    const int SC_MINIMIZE = 0xF020;
    const int SIZE_MINIMIZED = 1;

    /// <summary>The launchpad covers the screen: the dock (and its plate) stay out of the way.</summary>
    bool _launchpadOpen;
    readonly List<DockItem> _pinned = [];
    readonly List<DockItem> _folders = [];      // stacks, between the open apps and the trash
    readonly DockItem _trash = DockItem.CreateTrash();
    readonly List<DockItem> _entries = [];      // what is on screen, in order
    readonly List<DockSlot> _slots = [];
    readonly Dictionary<DockItem, DockItemView> _views = [];
    readonly Canvas _canvas = new();
    // alpha 必须 >= 2：分层窗口里 alpha=1 的像素会被当成完全透明直接穿透（鼠标到不了窗口），
    // 收起状态下顶部那条唤醒带就形同消失，鼠标推到最上面也唤不出 Dock。
    readonly Rectangle _hitArea = new() { Fill = new SolidColorBrush(Color.FromArgb(2, 0, 0, 0)) };
    // 玻璃、1px 描边、三层阴影全部由 BackdropWindow 画（同一个窗口）：
    // 它们分属两个窗口时，DWM 合成会让"阴影还在、玻璃没出来"的那一帧露在屏幕上。
    readonly SquircleSurface _label;
    readonly TextBlock _labelText;
    readonly DockLayout _layout = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Stopwatch StartupTiming = Stopwatch.StartNew();   // startup phase timing
    readonly DispatcherTimer _revealTimer;
    readonly DispatcherTimer _hideTimer;
    // Win+D / 显示桌面后的延迟核对：窗口最小化动画结束后确认确实回到空桌面（没回来就恢复自动收起）。
    DispatcherTimer? _showDesktopCheck;
    DispatcherTimer? _updateCheckTimer;
    int _taskbarYieldPx;          // 同边原生任务栏的停靠厚度（物理像素），Dock 向内平移这么多
    TaskbarLayout _taskbarLayout;

    bool EdgeTop => DockSettings.NormalizePosition(_config.Settings.Position) == "top";
    string IslandPosition => DockSettings.NormalizeIslandPosition(_config.Settings.IslandPosition);
    bool IslandAtBottom => IslandPosition == "bottom";
    bool DesktopOnly => !_config.Settings.AutoHide && !_config.Settings.ResidentOnMaximized;
    bool CanRetract => _config.Settings.AutoHide || DesktopOnly;
    bool EdgeRevealAllowed => _config.Settings.AutoHide || (DesktopOnly && _config.Settings.DesktopEdgeReveal);
    bool ReserveWorkArea => !_config.Settings.AutoHide && _config.Settings.ResidentOnMaximized;
    bool HideTimerOnLeave => _config.Settings.AutoHide || (DesktopOnly && EdgeRevealAllowed && MaximizedOnDockDisplay());

    /// <summary>仅桌面常驻：Dock 所在显示器上有没有最大化的应用窗口（有才收起；普通窗口只覆盖不收起）。</summary>
    bool MaximizedOnDockDisplay()
    {
        if (!DesktopOnly) return false;
        long now = Environment.TickCount64;
        if (_maxWindowCheckAt != 0 && now - _maxWindowCheckAt < 150) return _desktopMaximized;
        uint own = (uint)Environment.ProcessId;
        if (_winDesktopHold)
        {
            // Win+D / 显示桌面会把所有窗口临时最小化：别把它当成“没有最大化窗口”，否则 Dock 会来回收放。
            // 只有前台切回真实可见应用窗口，或原来那个最大化窗口已经关掉时，才恢复实时判定。
            IntPtr fg = GetForegroundWindow();
            bool fgIsVisibleApp = WindowRules.IsAppWindow(fg, own, requireNotMinimized: true)
                && !OverlayApps.IsShellHostClass(GetClassName(fg));
            bool maxGone = _desktopMaxHwnd != IntPtr.Zero && !IsWindow(_desktopMaxHwnd);
            if (!fgIsVisibleApp && !maxGone) return _desktopMaximized;
            _winDesktopHold = false;
            Log.Info("Desktop-only: Win+D hold ended");
        }
        _maxWindowCheckAt = now;
        var display = CurrentDisplay();
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != display.Handle) return true;
            if (OverlayApps.IsShellHostClass(GetClassName(hwnd))) return true;
            if (!WindowRules.IsAppWindow(hwnd, own, requireNotMinimized: true)) return true;
            if (!IsZoomed(hwnd)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        _desktopMaxHwnd = found;
        bool maximized = found != IntPtr.Zero;
        if (maximized != _desktopMaximized)
        {
            _desktopMaximized = maximized;
            Log.Info(maximized ? $"Desktop-only: maximized window in the way ({WindowRules.Describe(found)})" : "Desktop-only: no maximized window");
        }
        return maximized;
    }

    bool DesktopExitInstant => DockSettings.NormalizeDesktopExitStyle(_config.Settings.DesktopExitStyle) == "instant";

    /// <summary>
    /// 仅桌面常驻（DesktopOnly）平时不置顶：显现动画在普通层跑，被窗口挡住就挡住；
    /// 边缘强制呼出（_edgeForceTopmost）或滑动收回动画（_desktopExitTopmost）期间临时置顶，结束后降回普通层。
    /// </summary>
    void SyncDockTopmost() => ApplyDockTopmost(!DesktopOnly || _edgeForceTopmost || _desktopExitTopmost);

    /// <summary>仅桌面常驻滑动收回/边缘呼出退场收尾：滑动动画完全收完后再降回普通层。</summary>
    void CheckDesktopOnlyExit()
    {
        if (!DesktopOnly)
        {
            if (_edgeForceTopmost || _desktopExitTopmost)
            {
                _edgeForceTopmost = false;
                _desktopExitTopmost = false;
                ApplyDockTopmost(false);
            }
            return;
        }
        if ((_edgeForceTopmost || _desktopExitTopmost) && _hideRequested && _hide >= 0.995)
        {
            _edgeForceTopmost = false;
            _desktopExitTopmost = false;
            ApplyDockTopmost(false);
        }
    }

    /// <summary>
    /// 仅桌面常驻 + 最大化窗口 + 开启边缘呼出：Dock 隐藏时用指针位置检测边缘热区（不靠窗口置顶也能触发），
    /// 碰到就临时置顶强制呼出；呼出后指针 4 秒没动（或菜单/拖拽/岛交互）自动收起；
    /// 退场方式由 DesktopExitStyle 决定：slide 保持置顶滑动收回后再降层，instant 立刻隐藏降层。
    /// </summary>
    void CheckDesktopEdgeReveal()
    {
        if (!DesktopOnly || !EdgeRevealAllowed || _launchpadOpen || _hwnd == IntPtr.Zero)
        {
            if (_edgeForceTopmost) { _edgeForceTopmost = false; ApplyDockTopmost(_desktopExitTopmost); }
            return;
        }
        bool maximized = MaximizedOnDockDisplay();
        long now = Environment.TickCount64;
        if (!maximized)
        {
            if (_edgeForceTopmost) { _edgeForceTopmost = false; ApplyDockTopmost(_desktopExitTopmost); }
            return;
        }
        if (_edgeForceTopmost && _hideRequested) return; // 正在退场，由 CheckDesktopOnlyExit 统一收尾
        if (_edgeForceTopmost)
        {
            if (GetCursorPos(out var cur))
            {
                if (cur.X != _edgeLastX || cur.Y != _edgeLastY)
                {
                    _edgeLastX = cur.X; _edgeLastY = cur.Y; _edgeIdleAt = now;
                }
            }
            if (_menuOpen || _dragging || _pressed is not null || IslandHoldsDockNow())
            {
                _edgeIdleAt = now;
                return;
            }
            if (now - _edgeIdleAt >= EdgeRevealIdleMs)
            {
                Log.Info($"Desktop-only: edge reveal idle {EdgeRevealIdleMs}ms -> exit");
                _lockOpen = false;
                SetHideRequested(true, "edge-reveal-idle");
            }
            return;
        }
        if (!_hideRequested || _hide < 0.98) return;
        if (!GetCursorPos(out var pt)) return;
        var edge = ToScreenRect(ToWindow(_layout.RestPlateStart, 0, _layout.RestPlateEnd - _layout.RestPlateStart, 2));
        if (pt.X < edge.Left || pt.X > edge.Right || pt.Y < edge.Top || pt.Y > edge.Bottom) return;
        _edgeForceTopmost = true;
        _desktopExitTopmost = false;
        _edgeLastX = pt.X; _edgeLastY = pt.Y; _edgeIdleAt = now;
        Log.Info("Desktop-only: edge touched -> force reveal (temporary topmost)");
        ApplyDockTopmost(true);
        SetHideRequested(false, "edge-reveal");
    }

    void ApplyDockTopmost(bool want)
    {
        // 启动台开着时不改 Dock 的 z 序：启动台自己固定在置顶带最上面，Dock 不去抢。
        if (_launchpadOpen) return;
        if (_dockTopmost == want) return;
        _dockTopmost = want;
        Log.Info(want ? "Dock: topmost on" : "Dock: topmost off (desktop-only; normal windows can cover it)");
        uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        Topmost = want;
        _backdrop?.SetTopmost(want);
        if (want)
        {
            if (_backdrop?.Handle is { } bh && bh != IntPtr.Zero) SetWindowPos(bh, HWND_TOPMOST, 0, 0, 0, 0, flags);
            if (_hwnd != IntPtr.Zero) SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
            EnsurePlateTopmost();
        }
        else
        {
            if (_hwnd != IntPtr.Zero) SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            if (_backdrop?.Handle is { } bh && bh != IntPtr.Zero) SetWindowPos(bh, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            // 去掉置顶后放到当前前台应用窗口后面：已经打开的普通窗口直接盖住 Dock，不抬升、不闪。
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _hwnd && IsWindow(fg) && !IsOwnWindow(fg))
            {
                GetWindowThreadProcessId(fg, out uint fgPid);
                bool shell = OverlayApps.IsShellHostClass(GetClassName(fg)) || fgPid == _explorerPid;
                if (!shell && fgPid != _ownPid)
                {
                    if (_backdrop?.Handle is { } bh2 && bh2 != IntPtr.Zero) SetWindowPos(bh2, fg, 0, 0, 0, 0, flags);
                    if (_hwnd != IntPtr.Zero) SetWindowPos(_hwnd, fg, 0, 0, 0, 0, flags);
                }
            }
            if (_musicIsland is not null && IsIslandEmbedded(CurrentDisplay()))
                _musicIsland.SetTopmost(false);
        }
        if (want && _musicIsland is not null && IsIslandEmbedded(CurrentDisplay()))
            _musicIsland.SetTopmost(true);
    }

    bool IsOwnWindow(IntPtr hwnd)
    {
        if (hwnd == _hwnd) return true;
        if (_backdrop?.Handle is { } bh && bh == hwnd) return true;
        if (_musicIsland is not null && new WindowInteropHelper(_musicIsland).Handle == hwnd) return true;
        return false;
    }

    const int GameModeHotkeyId = 2;

    DockMetrics _m;
    double _plateThickness; // the plate follows the tallest icon while the dock magnifies
    double _breathe;        // 顶部呼吸幅度（DIU）：底板左右胀
    double _breath;         // 平滑后的呼吸量 0..1
    /// <summary>图标当前是不是处于"动画中"的采样模式（见 DockItemView.SetAnimatedScaling）。</summary>
    bool _iconsAnimating;
    double _breathPtr;      // 平滑后的呼吸中心（DIU）
    bool _breathPtrSet;
    AppBar? _appBar;
    WindowTracker? _tracker;
    SmtcMediaService? _smtc;
    MusicIslandWindow? _musicIsland;
    bool _islandGateAllowed = true;
    bool _islandOverlayOverlap;
    bool _onDesktop;
    bool _islandWasShown;
    bool _islandEmbedded;
    bool _islandEmbeddedDockVisible;
    bool _desktopMaximized;
    bool _wasDesktopMaximized;
    bool _winDesktopHold;         // 仅桌面常驻：Win+D 期间冻结最大化判定，Dock 不因显示桌面而收放
    IntPtr _desktopMaxHwnd;       // 上次判成最大化的窗口（Win+D 后确认它是不是真的被关了）
    long _maxWindowCheckAt;
    bool _edgeForceTopmost;       // 仅桌面常驻+最大化：碰边缘临时强制呼出并置顶，空闲后自动降回普通层
    bool _desktopExitTopmost;     // 仅桌面常驻退出动画（滑动收回）期间临时置顶，收完降回普通层
    long _edgeIdleAt;
    int _edgeLastX, _edgeLastY;
    bool _dockTopmost = true;
    // 岛所在屏的最大化/压在岛上的贴靠覆盖：立即进入、退出需短暂稳定（见 IslandScreenState.CoverageLatch）。
    // 系统关闭动画时不等待稳定窗口；100ms 在 120ms tick 上约等于“连续两个采样点”。
    readonly IslandScreenState.CoverageLatch _islandCoverage = new(IslandScreenState.AnimationsEnabled() ? 100 : 0);
    IntPtr _islandCoverageDisplay;
    bool _islandHoldsDock;
    Hotkey? _gameModeHotkey;
    TrayIcon? _tray;
    long _trayMenuAt;
    StackWindow? _stack;
    DockItem? _stackClosedItem;
    long _stackClosedAt;
    /// <summary>通知相关日志的节流时间戳（微信一秒能闪好几条，不节流会把 log.txt 撑大）。</summary>
    long _attentionLogAt;
    DispatcherTimer? _trashTimer;
    readonly DispatcherTimer _trashDebounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    RecycleBin.Watch? _trashWatch;
    bool _trashEmpty = true;
    bool _trashChecking, _trashRecheck;
    long _trashCheckedAt;
    bool _trashDropHover;
    IntPtr _hwnd;
    uint _taskbarCreatedMessage;
    uint _quitMessage;
    uint _reloadMessage;
    uint _explorerPid;
    RECT _windowPx;
    double _scale = 1;

    // Monitors: the dock's monitor (empty = the primary), where it was last placed, and the layout of all monitors
    string _displayName;
    Display? _currentDisplayCache;
    string _chosenDisplay;
    IntPtr _placedMonitor;
    string _displayLayout = "";
    readonly DispatcherTimer _displayCheck = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>
    /// 强制紧凑 GC 是否正在跑（0/1）。UI 线程置位、后台线程复位，必须用 Interlocked ——
    /// 原来用 bool 跨线程读写没有同步，读取可能被提升，GC 就再也不跑了。
    /// </summary>
    int _compacting;

    /// <summary>强制紧凑 GC 会阻塞调用线程 100~500ms，绝不能放在 UI 线程上（Explorer 会跟着等）。</summary>
    void CompactInBackground()
    {
        if (Interlocked.CompareExchange(ref _compacting, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            try { Core.Memory.Compact(); }
            catch (Exception ex) { Log.Error(ex, "Compacting memory"); }
            finally { Interlocked.Exchange(ref _compacting, 0); }
        });
    }

    ForegroundWatcher? _foregroundWatcher;   // 前台/尺寸变化即时触发全屏检测
    ZOrderWatcher? _zOrderWatcher;           // 别的置顶窗口被激活/重排时立即把岛顶回最前
    readonly DispatcherTimer _fullscreenCheck = new() { Interval = TimeSpan.FromMilliseconds(120) };   // 120ms：全屏入场要"跟手"，500ms 会明显慢半拍
    // 岛在屏上时高频（15ms）检查是否有别的置顶窗口（如 ZCode）被激活后压到岛上；
    // 只做廉价的 z-order 检查，真的被压住才 SetWindowPos，不做盲目的周期性重排。
    readonly DispatcherTimer _islandTopGuard = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
    readonly DispatcherTimer _followTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    /// <summary>Win+D / 显示桌面 / 别的程序把我们的窗口藏起来时，用它自己找回来。</summary>
    readonly DispatcherTimer _shellGuard = new();

    /// <summary>
    /// 前台游戏判定的停留门槛：Alt+Tab 路过游戏时先等 1 秒，确认它真的停在前台再切勿扰，
    /// 否则每划过一个游戏窗口都会连发"勿扰开/关"两条通知（2026-11-30 审计）。
    /// </summary>
    readonly DispatcherTimer _gameDebounce = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>空闲时把工作集交还系统的计时器（见 Core/Memory.cs）。</summary>
    readonly DispatcherTimer _idleTrim = new();
    int _edgeDwell;

    // Sleep, lock, screen off: why the dock is paused (it runs again when none is left)
    readonly HashSet<string> _pauseReasons = [];
    readonly DispatcherTimer _settleTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    IntPtr _powerNotify;
    DispatcherTimer? _diagTimer;
    /// <summary>WTSRegisterSessionNotification 成功过一次才注销（重复注销没有意义，也可能报错）。</summary>
    bool _sessionNotifyRegistered;
    double _length;     // along the edge, DIP
    double _thickness;  // away from the edge, DIP

    // Interaction state
    double? _pointer;
    bool _hovered;
    int _hoverIndex = -1;
    DockItem? _pressed;
    IntPtr _foregroundAtPress;
    bool _startOpenAtPress;
    bool _menuOpen;
    bool _fullscreen;
    /// <summary>任务栏托盘/开始菜单/桌面右键菜单在屏时按住 Dock：这期间一律不收起（用户定的口径）。</summary>
    bool _systemUiOpen;
    /// <summary>上一帧的"桌面上没有应用窗口"状态：只在桌面→有窗口的那次转变上立即请求收起。</summary>
    bool _wasOnDesktop = true;
    /// <summary>从 Dock 点启动时拿到的根进程 PID / 根 exe 名 / Job：用来沿进程树或 Job 判断这次启动的窗口出来没有
    /// （提权/启动器/broker 可能把窗口开在别的进程里）。</summary>
    HashSet<uint>? _launchRoots;
    string? _launchExeName;
    LaunchJob? _launchJob;
    long _launchStartedAt;
    IntPtr _launchForegroundAtClick;
    /// <summary>上次检查固定项目标是否还在的时间（卸载后隐藏残留图标，2 秒节流）。</summary>
    long _pinnedCheckAt;
    bool _gameInFront;      // 前台是配置里标成"游戏"的那个 exe（窗口化也算，见 RefreshForegroundGame）
    bool _gameCandidate;        // 去抖期间的候选状态：稳定 1 秒才写进 _gameInFront
    bool _gameStateKnown;       // 启动时第一次判定直接生效，不走去抖
    string? _gameExeName;   // 前台游戏的文件名（通知里写"检测到游戏窗口：yysls.exe"用）
    readonly GameModeNoticeTracker _gameNoticeTracker = new(); // 只有通知真正发出成功才记账，失败按退避重试
    int _gameNoticeFailures;
    DispatcherTimer? _noticeRetryTimer;
    bool _noticeRetryHandlerAttached;
    bool _dndAnnounceReady;     // 启动阶段不弹（先算一遍当前状态再说）
    (double U0, double U1, double V0, double V1) _zone;

    // Drag state: reordering / removing a pinned icon, and dropping a file on the dock
    Point _pressPos;
    bool _dragging;
    int _entryCount = -1;    // 上一帧的图标数量：变化了才让玻璃窗口收缩宽度
    bool _dragRemove;
    DockItem? _dragItem;
    double _dragU, _dragV, _dragFracU, _dragFracV, _iconBase;
    Rect _dragRect;
    DockItem? _dropGhost;

    // Animation state
    double _magnify;        // 0 rest .. 1 magnified
    double _hide;           // 0 shown .. 1 hidden
    bool _hideRequested;
    readonly Spring _hideSpring = new(1, HideEpsilon);
    bool _everHovered;      // 鼠标真正碰过 Dock（区别于启动滑入动画）
    bool _lockOpen;         // 桌面上被手动呼出过 → 保持展开，直到出现窗口
    bool _lockOpenLogged;   // 只为了在日志里留一条"桌面锁何时开/关、为什么"
    bool _desktopProbeLogged;   // 启动后第一帧把"桌面判定"连同挡路的那个窗口记一行
    bool _animating;
    DispatcherTimer? _hideWatchdog;   // hideTarget 的驱动源在外部，渲染停了要有人补一脚
    double _lastTick;
    bool _placePending;
    /// <summary>上一帧玻璃板是不是显示着的：只在"藏 → 显"的那一帧查一次背板置顶（见 <see cref="EnsurePlateTopmost"/>）。</summary>
    bool _plateShown;
    /// <summary>上次画图标用的主题：描边取色跟主题走（见 <c>IconArt</c>），切深浅色时要重画。</summary>
    bool _iconsDark = Theme.IsDark;

    public DockWindow(DockConfig config, BackdropWindow backdrop)
    {
        _config = config;
        _backdrop = backdrop;
        _m = BuildMetrics();
        _plateThickness = _m.PlateThickness;

        Title = "MacDock";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowDrop = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0;
        Top = 0;
        Width = 200;
        Height = 100;

        // The dock plate lives in its own window; keep it right below us in the z-order.
        new WindowInteropHelper(this).Owner = backdrop.Handle;

        _labelText = new TextBlock
        {
            FontFamily = Typo.Ui,
            FontSize = 12.5,
        };
        _label = new SquircleSurface
        {
            Radius = 6,
            Padding = new Thickness(8, 2, 8, 3), // macOS: 8 to the sides, enough above and below for the ascenders
            BorderThickness = new Thickness(1),
            Child = _labelText,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            // 不再给气泡加 DropShadowEffect：这些效果在 WPF 里是软件光栅化，放大动画时每帧都要重算。
        };
        Panel.SetZIndex(_label, 1000);

        // Under the icons (added first): a magnified icon reaches above the plate and must not be crossed by the rim.
        _canvas.Children.Add(_hitArea);
        _canvas.Children.Add(_label);
        foreach (var itemConfig in config.Items)
            _pinned.Add(new DockItem(itemConfig, config.AppOverrideFor(itemConfig.Target)));
        foreach (var folderConfig in config.Folders) _folders.Add(new DockItem(folderConfig));
        // 启动时目标已经不在的固定项直接以 Presence=0 起步，别先闪一下图标再收起。
        UpdatePinnedAvailability(immediate: true);
        // 回收站左侧那条线是"文件夹分隔符"：有文件夹时才该出现。
        // 原来是写死 Presence = 1，哪怕一个文件夹都没有，回收站左边也永远挂着一根白线。
        RebuildEntries();
        Content = _canvas;

        _revealTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RevealDelayMs) };
        _revealTimer.Tick += (_, _) =>
        {
            _revealTimer.Stop();
            if (_hovered) SetHideRequested(false, "revealTimer");
        };
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HideDelayMs) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (IslandHoldsDockNow()) { HoldDockForIsland(); return; }
            if (!_hovered && !_menuOpen && (_config.Settings.AutoHide || (DesktopOnly && MaximizedOnDockDisplay()))) SetHideRequested(true, "hideTimer");
        };

        _hideRequested = config.Settings.AutoHide;
        _hide = _hideRequested ? 1 : 0;
        _hideSpring.Snap(_hide);

        _displayName = _chosenDisplay = config.Settings.Display;
        _currentDisplayCache = null;
        _displayCheck.Tick += (_, _) =>
        {
            _displayCheck.Stop();
            CheckDisplays();
        };
        // 与原生任务栏共存：它占住 Dock 所在的那条边时先让开，收回去再放回来。
        // 不变量：_fullscreen 为真 → Dock 和玻璃板都必须藏着；为假 → 都必须显示。
        // 任何一条路径（ABN 通知、让位、兜底显示…）想偷偷改状态，这里 120ms 内拉回一致。
        _fullscreenCheck.Tick += (_, _) => EnforceFullscreenInvariant();
        _fullscreenCheck.Tick += (_, _) => RefreshTaskbarYield();
        _fullscreenCheck.Tick += (_, _) => { if (DesktopOnly && MaximizedOnDockDisplay() != _wasDesktopMaximized) EnsureAnimating(); };
        _fullscreenCheck.Tick += (_, _) => CheckIslandOverlayGate();
        _fullscreenCheck.Tick += (_, _) => CheckLaunchProgress();
        _fullscreenCheck.Tick += (_, _) => EnsureMusicIslandOnTop();
        _fullscreenCheck.Tick += (_, _) => CheckDesktopOnlyExit();
        _fullscreenCheck.Tick += (_, _) => CheckDesktopEdgeReveal();
        _fullscreenCheck.Tick += (_, _) => SyncDockTopmost();
        _fullscreenCheck.Tick += (_, _) => EnsurePlateTopmost();
        _islandTopGuard.Tick += (_, _) => EnsureMusicIslandOnTop();
        _fullscreenCheck.Tick += (_, _) => UpdateIslandCoverage();
        _fullscreenCheck.Tick += (_, _) => WatchIslandHold();
        _fullscreenCheck.Tick += (_, _) => PlaceDockAboveIsland();
        _fullscreenCheck.Tick += (_, _) => UpdatePinnedAvailability();
        // 注：曾经有个每 120ms 采样的 EnsureDockOnTop 兜底（被别的 TOPMOST 窗口压住就重排 z 序），
        // 实测副作用更大：收起/展开时采样点落在空白处会误判"被覆盖"，反复 SetWindowPos 打断
        // MouseLeave，导致呼出来收不回去。已删除，别再加回来（2026-11-29 清理）。
        _fullscreenCheck.Tick += (_, _) =>
        {
            if (!_launchpadOpen)
            {
                string? fgClass = GetClassName(GetForegroundWindow());
                // 原生开始菜单 / 任务视图出现 = 用户按了 Win 或 Alt+Tab。
                // 这条驱动**不依赖键盘钩子**：全屏游戏以管理员权限运行时（燕云 launcher 的 manifest
                // 就是 requireAdministrator），我们普通权限装的高级键盘钩子收不到它的按键（UIPI），
                // 但"前台变成开始菜单"这个窗口事件照样收得到 —— 所以外壳必须跟着开始菜单走。
                if (StartMenuOnScreen())
                {
                    // 正在关菜单（第二次按 Win）时不续期：否则外壳会赖到菜单关掉之后再等 1.2 秒才走
                    if (!_winClosing)
                    {
                        _startWasOnScreen = true;
                        _winHoldUntil = Math.Max(_winHoldUntil, Environment.TickCount64 + 800);
                        if (_fullscreen)
                        {
                            Log.Info("Start menu on screen (tick) - surfacing the shell");
                            SetFullscreen(false, immediate: true);
                        }
                        EnsureShellVisible();
                    }
                    CheckStuckTaskSwitcher();
                    return;
                }
                _winClosing = false;   // 菜单已经不在屏上：清掉"正在关"的标记
                // 全屏窗口被最小化（Win+D / 显示桌面 / 游戏自己最小化）→ 用户回到了桌面，shell 必须出来
                if (_fullscreen && _fullscreenOwner != IntPtr.Zero && IsIconic(_fullscreenOwner))
                {
                    Log.Info("Fullscreen owner minimized - restoring shell");
                    SetFullscreen(false, immediate: true);
                    EnsureShellVisible();
                    CheckStuckTaskSwitcher();
                    return;
                }
                if (fgClass is "Progman" or "WorkerW")
                {
                    if (_fullscreen) { Log.Info("Show desktop detected (tick) - restoring shell"); SetFullscreen(false, immediate: true); }
                    if (!AnyVisibleAppWindow()) ShowDesktopSurface("show-desktop-tick");
                    else EnsureShellVisible();
                }
                else
                {
                    if (!ShellHoldActive()) SetFullscreen(DetectFullscreenApp());
                }
            }
            CheckStuckTaskSwitcher();
        };
        UiWatchdog.Start(Dispatcher);
        InteractionWatchdog.Start();
        _fullscreenCheck.Start();
        _shellGuard.Start();

        // 事件驱动：前台一变就立刻判断（有些播放器不发 appbar 通知，靠轮询会慢半拍）
        _foregroundWatcher = new ForegroundWatcher(() =>
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 前台变了：桌面锁 / 隐藏目标都要立刻按新状态算，先作废窗口计数缓存，
                // 否则帧循环可能已经停了，要等 1.2 秒的兜底看门狗才动（用户："收得有点慢"）。
                _anyWindowAt = 0;
                _maxWindowCheckAt = 0;
                // 系统菜单/托盘例外也要在这一拍就成立：晚 120ms 就会出现"先收一下再弹回来"的闪动。
                bool startMenu = StartMenuOnScreen();
                UpdateSystemUiHold(startMenu || ShellMenuForeground());
                if (!_launchpadOpen)
                {
                    string? fgClass = GetClassName(GetForegroundWindow());
                    if (startMenu)
                    {
                        // 同 tick 里的那段：开始菜单出现就放出外壳，不看键盘钩子（UIPI 会挡掉游戏前台时的按键）。
                        // 正在关菜单（第二次按 Win）时不续期，让外壳跟着菜单一起收回去。
                        if (!_winClosing)
                        {
                            _startWasOnScreen = true;
                            _winHoldUntil = Math.Max(_winHoldUntil, Environment.TickCount64 + 800);
                            if (_fullscreen)
                            {
                                Log.Info("Start menu on screen (event) - surfacing the shell");
                                SetFullscreen(false, immediate: true);
                            }
                            EnsureShellVisible();
                        }
                    }
                    else if (fgClass is "Progman" or "WorkerW")
                    {
                        _winClosing = false;   // 菜单已经不在屏上：清掉"正在关"的标记
                        // Win+D / 显示桌面：用户明确要回桌面，全屏判断必须让路
                        if (_fullscreen)
                        {
                            Log.Info("Show desktop detected - restoring shell");
                            SetFullscreen(false, immediate: true);
                        }
                        if (!AnyVisibleAppWindow()) ShowDesktopSurface("show-desktop");
                        else EnsureShellVisible();
                    }
                    else
                    {
                        _winClosing = false;
                        if (!ShellHoldActive()) SetFullscreen(DetectFullscreenApp());
                    }
                }
                // 前台切到/离开系统浮层时立即执行岛的显隐；普通应用切换时只做节流的遮挡检查。
                SyncMusicIsland();
                EnsureMusicIslandOnTop();
                // 起一帧让 OnRendering 按新状态重算 hideTarget（渲染循环空闲时否则没人算）
                EnsureAnimating();
            }), System.Windows.Threading.DispatcherPriority.Input));
        _foregroundWatcher.Start();
        _zOrderWatcher = new ZOrderWatcher(OnZOrderChanged);
        _zOrderWatcher.Start();
        // 启动把图标都解完之后做一次紧凑 GC + trim
        Dispatcher.BeginInvoke(new Action(CompactInBackground),
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (CommandLine.PreviewMenu)
            Dispatcher.BeginInvoke(new Action(PreviewMenuForDiagnostics), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (CommandLine.PreviewSettings)
            Dispatcher.BeginInvoke(new Action(ShowSettings), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (CommandLine.PreviewAdd)
            Dispatcher.BeginInvoke(new Action(() => AddToLaunchpadDialog.Ask(this)), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        _followTimer.Tick += (_, _) => FollowPointer();
        _shellGuard.Interval = TimeSpan.FromSeconds(5);
        _shellGuard.Tick += (_, _) =>
        {
            EnsureShellVisible();
            // 低级钩子会被 Windows 在异常情况下悄悄摘掉；掉了就重装，保证 Win/F4 一直可用
            bool keyLog = Environment.GetCommandLineArgs().Contains("--keylog");
            if (!KeyLauncher.HookAlive)
            {
                Log.Info("Key hook lost - reinstalling");
                KeyLauncher.Reinstall(_config.Settings.LaunchpadKey, keyLog);
            }
            else if (KeyLauncher.NeedsRefresh)
            {
                // 句柄非零不等于钩子还在（系统摘钩后句柄照样有效），所以定期无条件重建：
                // 否则用户会遇到"按 F4 没反应，重启外壳才好"（2026-11-22 报的问题）。
                Log.Info("Key hook refresh");
                KeyLauncher.Reinstall(_config.Settings.LaunchpadKey, keyLog);
            }
        };

        // 空闲 trim：20 秒没动画、没菜单、启动台没开，就把工作集交还系统
        _idleTrim.Interval = TimeSpan.FromSeconds(20);
        _idleTrim.Tick += (_, _) =>
        {
            if (_animating || _menuOpen || _launchpadOpen || _dragging) return;
            Core.Memory.Trim();
        };
        _idleTrim.Start();
        _settleTimer.Tick += (_, _) =>
        {
            // Monitors and Explorer settle a few seconds after waking up: look once more.
            _settleTimer.Stop();
            Revalidate();
        };
        _trashDebounce.Tick += (_, _) =>
        {
            _trashDebounce.Stop();
            CheckTrash();
        };
        _gameDebounce.Tick += (_, _) =>
        {
            _gameDebounce.Stop();
            RefreshForegroundGame();   // 候选状态已经稳定 1 秒：这次判定会直接生效
        };

        Typo.Crisp(this);
        ApplyTheme();
        DpiChanged += (_, _) => SchedulePlace();
    }

    double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>
    /// 勿扰生效中：手动开了打游戏勿扰模式，或者开了"进游戏自动勿扰"且前台是全屏应用、
    /// 或者前台是配置里标成游戏的那个 exe（窗口化的游戏没有全屏特征，只能按 exe 认）。
    /// 生效期间通知只记日志，不弹呼吸、不为了呼吸把 Dock 留在屏幕上（见 <see cref="OnAttentionRequested"/>）。
    /// </summary>
    bool NotifySuppressed =>
        _config.Settings.GameMode || (_config.Settings.GameModeAuto && (_fullscreen || _gameInFront));

    DockMetrics BuildMetrics()
    {
        var s = _config.Settings;
        double? gap = s.DesktopEdgeGap;
        return new DockMetrics(s.IconSize, s.Magnification ? Math.Max(s.MagnifiedSize, s.IconSize) : s.IconSize, gap);
    }

    string _fitKey = "";
    DockMetrics? _fitMetrics;

    /// <summary>按当前图标数和可用长度收缩实际图标尺寸；缓存只在图标数/长度/配置变化时重算。</summary>
    void RefreshFitMetrics()
    {
        var configured = BuildMetrics();
        if (_length <= 0)
        {
            _m = configured;
            _fitKey = "";
            _fitMetrics = null;
            return;
        }
        int appCount = 0;
        foreach (var entry in _entries)
            if (entry.Kind != DockItemKind.Separator && entry.TargetPresence > 0) appCount++;
        string key = $"{_length:0.##}|{configured.IconSize:0.##}|{configured.MaxSize:0.##}|{configured.EdgeGap:0.##}|{_entries.Count}|{appCount}";
        if (key == _fitKey && _fitMetrics is not null)
        {
            _m = _fitMetrics;
            return;
        }
        var slots = new List<DockSlot>(_entries.Count);
        foreach (var entry in _entries)
            slots.Add(new DockSlot(entry.Kind != DockItemKind.Separator, entry.TargetPresence > 0 ? 1 : 0, entry.IsStart));
        _fitMetrics = DockLayout.FitMetrics(configured, slots, _length);
        _fitKey = key;
        _m = _fitMetrics;
    }

    // ───────────────────────── Window setup & placement ─────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        MakeToolWindow(_hwnd);
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        _quitMessage = RegisterWindowMessage(CommandLine.QuitMessageName);
        _reloadMessage = RegisterWindowMessage(CommandLine.ReloadMessageName);


        _gameModeHotkey = Hotkey.Register(_hwnd, GameModeHotkeyId, _config.Settings.GameModeHotkey);        // 一行现场：勿扰开关、自动勿扰、热键是否真的抢到了（被别的程序占用时 Hotkey.Register 只记日志）。
        Log.Info($"DND: game mode={(_config.Settings.GameMode ? "on" : "off")} auto={_config.Settings.GameModeAuto} hotkey={(_gameModeHotkey?.Text ?? "none")}");
        Log.Info($"DND: game list (Game Bar) {GameLibrary.Describe()}, manual {_config.Settings.GameApps.Count}");

        _appBar = new AppBar(_hwnd);
        _appBar.Register();
        _explorerPid = TaskbarState.ExplorerProcessId();
        _displayLayout = Displays.Layout();
        Place();
        PresetStartupSlide();

        StartTrashWatch();
        // 只管启动台热键（F4）：全屏应用在前台时不响应；Esc 由钩子兜底关启动台
        // 按 Win：第一时间把 Dock 放出来（原生开始菜单由系统自己弹，我们不碰键）
        KeyLauncher.OnWinDown = OnWinKeyDown;
        KeyLauncher.OnShowDesktop = OnWinShowDesktop;
        KeyLauncher.OnLaunchpadTap = OnLaunchpadKey;
        KeyLauncher.Install(_config.Settings.LaunchpadKey, Environment.GetCommandLineArgs().Contains("--keylog"));
        _tracker = new WindowTracker(_hwnd);
        _tracker.MinimizeTarget = MinimizeTargetFor;
        _tracker.Changed += SyncWindows;
        _tracker.Activated += OnWindowActivated;
        _tracker.AttentionRequested += OnAttentionRequested;
        // 玻璃背后的东西变了就重读一次底座亮度（墨水层自适应）。
        BackdropWatch.Start();
        BackdropWatch.Changed += OnBackdropChanged;
        BackdropWatch.Moved += OnBackdropMoved;
        SyncWindows();
        RefreshForegroundGame(); // 启动时前台可能就是一个窗口化的游戏
        // 通知身份与图标先备好（AUMID 注册 + ico→png），但启动这一刻不弹：把当前状态记成"已通知过"。
        DndNotifier.EnsureRegistered();
        _gameNoticeTracker.Seed(NotifySuppressed);
        _dndAnnounceReady = true;
        // 通知区域托盘图标：左键打开设置，右键菜单带打游戏勿扰开关。
        _tray = new TrayIcon(_hwnd);
        UpdateTray();
        long afterTracker = StartupTiming.ElapsedMilliseconds;
// 常开内存/资源快照（5 分钟一行，用来长期观察是否泄漏；--diag 只额外带事件计数）
        StartDiagnostics();

        // Lock, user switch (session), sleep and screen off (power): pause, then check everything again.
        _sessionNotifyRegistered = WTSRegisterSessionNotification(_hwnd, 0);
        var displayState = GUID_CONSOLE_DISPLAY_STATE;
        _powerNotify = RegisterPowerSettingNotification(_hwnd, ref displayState, 0);

        Log.Info($"StartupTiming: windows={afterTracker}ms placedEarly=yes");
        UpdateFollowTimer();
        if (AutoStart.IsAutoStartLaunch) LaunchOpenAtStartItems();

        // 启动台铺满整屏时 Dock 让位（macOS 的启动台会盖住 Dock），关掉再露出来。
        LaunchpadWindow.OpenChanged += OnLaunchpadOpenChanged;
        ReconcileMusicIsland();
    }

    /// <summary>开机自启时"从下往上滑出"的时长（日常打开 Dock 没有任何动画）。</summary>
    const int StartupSlideMs = 380;

    /// <summary>
    /// 开机自启时，在窗口首次渲染前把 Dock 画布和背板预置到"屏幕外侧"的滑入起点。
    /// 否则首帧会先在终点位置显示几十毫秒，等 OnContentRendered 才跳到屏外滑入（即"开机闪一下"）。
    /// </summary>
    void PresetStartupSlide()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!AutoStart.IsAutoStartLaunch) return;
        double from = _m.EdgeGap + _m.PlateThickness;
        double offset = EdgeTop ? -from : from;
        _canvas.RenderTransform = new TranslateTransform(0, offset);
        _backdrop.PresetSlideIn(EdgeTop ? from : -from);
    }

    void SlideInAtStartup()
    {
        try
        {
            // 起始位置：整块 Dock 停在屏幕外侧，然后滑进来（底部 Dock 从下方滑入）。
            double from = _m.EdgeGap + _m.PlateThickness;
            double offset = EdgeTop ? -from : from;
            var slide = _canvas.RenderTransform as TranslateTransform ?? new TranslateTransform(0, offset);
            _canvas.RenderTransform = slide;
            var motion = new System.Windows.Media.Animation.DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(StartupSlideMs))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
            };
            // 动画结束后把基值归零再卸掉动画，避免以后清动画时 Dock 弹回屏幕外
            motion.Completed += (_, _) =>
            {
                slide.Y = 0;
                slide.BeginAnimation(TranslateTransform.YProperty, null);
            };
            slide.BeginAnimation(TranslateTransform.YProperty, motion);
            _backdrop.SlideIn(StartupSlideMs, EdgeTop ? from : -from);
            Log.Info($"StartupSlide: {StartupSlideMs}ms, from {offset:0} DIU (dock + plate, {(EdgeTop ? "top" : "bottom")})");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Sliding the dock in at startup");
        }
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (AutoStart.IsAutoStartLaunch) SlideInAtStartup();
        Place();

        // hideTarget 取决于"屏幕上有没有窗口"，这个条件的变化不一定伴随我们自己的渲染。
        // 而 hideTarget 只在 OnRendering 里算，OnRendering 一旦把自己从
        // CompositionTarget.Rendering 上摘掉（没有动画时），就再也不会重算 ——
        // 表现就是"窗口都出来了，Dock 却不自己收起，得鼠标碰一下才动"。
        // 这里每 700ms 补一脚 EnsureAnimating，让它有机会重新判断。
        _hideWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _hideWatchdog.Tick += (_, _) => EnsureAnimating();
        _hideWatchdog.Start();

        Task.Run(LaunchpadModel.Prewarm);

        if (_config.Settings.AutoCheckUpdates)
        {
            _updateCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _updateCheckTimer.Tick += async (_, _) =>
            {
                _updateCheckTimer?.Stop();
                await CheckForUpdatesOnStartupAsync();
            };
            _updateCheckTimer.Start();
        }
    }

    async Task CheckForUpdatesOnStartupAsync()
    {
        if (!_config.Settings.AutoCheckUpdates) return;
        try
        {
            var result = await UpdateChecker.CheckAsync(force: true);
            if (result.Status == UpdateStatus.Failed)
            {
                Log.Info($"Update: check failed ({result.Error})");
                return;
            }
            if (result.Status != UpdateStatus.Available || result.Update is not { } info) return;
            Log.Info($"Update: {info.Version} available (current {AppInfo.Version})");
            if (!NotifySuppressed
                && !DndNotifier.Show(Loc.T("Update available"),
                    Loc.T("{0} {1} is available — open Settings → About to install.", AppInfo.Name, info.Version)))
                Log.Info($"Update: toast reminder not shown ({DndNotifier.LastError})");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Checking for updates on startup");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        ClearLaunchTracking();
        _tracker?.Dispose();
        ReleaseShell();
        base.OnClosed(e);
    }

    /// <summary>Releases the Dock's reserved screen space, hotkeys and timers. The native taskbar is never touched.</summary>
    public void ReleaseShell()
    {
        FlushPendingSettingsSave();
        StopMusicIsland();
        _gameModeHotkey?.Dispose();
        _gameModeHotkey = null;
        _tray?.Dispose();
        _tray = null;
        _stack?.Close();
        Try(() => _appBar?.Dispose(), "Releasing the Dock's screen space");
        _appBar = null;
        KeyLauncher.Uninstall();
        // 退出时把所有还在跑的心跳/定时器停干净。原来只停了三只（follow/fullscreen/trash），
        // 剩下的会在 ReleaseShell 之后继续 tick 已释放的对象（句柄/定时器要到进程退出才回收）。
        _followTimer.Stop();
        _revealTimer.Stop();
        _hideTimer.Stop();
        _trashDebounce.Stop();
        _displayCheck.Stop();
        _shellGuard.Stop();
        _idleTrim.Stop();
        _settleTimer.Stop();
        _diagTimer?.Stop();
        _diagTimer = null;
        _gameDebounce.Stop();
        _hideWatchdog?.Stop();
        _hideWatchdog = null;
        _noticeRetryTimer?.Stop();
        _updateCheckTimer?.Stop();
        _updateCheckTimer = null;
        if (_animating)
        {
            CompositionTarget.Rendering -= OnRendering;
            _animating = false;
        }
        _foregroundWatcher?.Dispose();
        _foregroundWatcher = null;
        _zOrderWatcher?.Dispose();
        _zOrderWatcher = null;
        _fullscreenCheck.Stop();
        _islandTopGuard.Stop();
        _trashTimer?.Stop();
        _trashTimer = null;
        _trashWatch?.Dispose();
        _trashWatch = null;
        if (_hwnd != IntPtr.Zero && _sessionNotifyRegistered)
        {
            _sessionNotifyRegistered = false;
            Try(() => WTSUnRegisterSessionNotification(_hwnd), "Unregistering the session notification");
        }
        if (_powerNotify != IntPtr.Zero) UnregisterPowerSettingNotification(_powerNotify);
        _powerNotify = IntPtr.Zero;

        static void Try(Action action, string context)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error(ex, context);
            }
        }
    }

    /// <summary>
    /// 启动台打开时 Dock 不隐藏也不动 z 序（启动台自己固定在最上层，见 LaunchpadWindow）；
    /// Dock 只停掉悬停放大与呼吸，关掉后恢复。
    /// </summary>
    void OnLaunchpadOpenChanged(bool open)
    {
        try
        {
            _launchpadOpen = open;
            if (open)
            {
                SetHovered(false);
            }
            else
            {
                SchedulePlace();
                // 启动台一关就把 77 个图标位图早点还掉（实测从 214MB 回落到 120MB 私有内存）
                Dispatcher.BeginInvoke(new Action(CompactInBackground), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Adjusting the dock for the launchpad");
        }
    }

    void SchedulePlace()
    {
        if (_placePending) return;
        _placePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _placePending = false;
            Place();
        });
    }

    /// <summary>The monitor the dock is on: the one chosen (or reached by the pointer), else the primary.</summary>
    Display CurrentDisplay() => _currentDisplayCache ??= Displays.ByNameOrPrimary(_displayName);

    /// <summary>Win+D：自动隐藏模式照旧回桌面；仅桌面常驻模式下冻结最大化判定，Dock 保持原状（不弹也不收）。</summary>
    void OnWinShowDesktop()
    {
        if (DesktopOnly)
        {
            if (!_winDesktopHold)
            {
                _winDesktopHold = true;
                _maxWindowCheckAt = 0;
                Log.Info("Win+D ignored (desktop-only: Dock state stays put)");
            }
            return;
        }
        ShowDesktopSurface("win+d");
    }

    /// <summary>
    /// Win+D（显示桌面）会去最小化所有顶层窗口；Explorer 重启或别的外壳程序也可能顺手藏掉我们。
    /// 这里是兜底：只要不是我们主动收起来的，就把 Dock 和玻璃板重新显示出来，并重申 topmost。
    /// </summary>
    /// <summary>
    /// Win+D / 点击任务栏“显示桌面”：回到空桌面时 Dock 和灵动岛都要显示出来。
    /// 这里把桌面锁打开并撤销收起请求；450ms 后核对窗口是否真的都最小化了，若没有（例如再按一次 Win+D 还原窗口）恢复自动收起。
    /// </summary>
    void ShowDesktopSurface(string reason)
    {
        if (_launchpadOpen) return;
        // 仅桌面常驻：Win+D / 显示桌面不参与 Dock 的显隐（不锁桌面、不强行拉起、不触发布局动画）
        if (DesktopOnly) return;
        bool changed = false;
        if (_fullscreen) { SetFullscreen(false, immediate: true); changed = true; }
        if (!_lockOpen) { _lockOpen = true; changed = true; }
        _hideTimer.Stop();
        _revealTimer.Stop();
        if (_hideRequested) { SetHideRequested(false, "show-desktop"); changed = true; }
        // Win+D 还会从外部把主窗口/玻璃窗口藏起来，即使 Dock 状态没变也要把真实窗口拉回来。
        EnsureShellVisible();
        if (!changed) { _backdrop?.SetVisible(true); if (_hide < 0.5) UpdateFrame(); return; }
        Log.Info($"Show desktop ({reason}): surfacing Dock + island");
        UpdateIslandCoverage();
        SyncMusicIsland();
        EnsureAnimating();
        if (_showDesktopCheck is null)
        {
            _showDesktopCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _showDesktopCheck.Tick += (_, _) => ReconcileShowDesktop();
        }
        if (!_showDesktopCheck.IsEnabled) _showDesktopCheck.Start();
    }

    void ReconcileShowDesktop()
    {
        _showDesktopCheck?.Stop();
        if (_launchpadOpen) return;
        _anyWindowAt = 0;
        bool onDesktop = !AnyVisibleAppWindow();
        if (onDesktop)
        {
            _lockOpen = true;
            if (_hideRequested) SetHideRequested(false, "show-desktop");
            EnsureAnimating();
            return;
        }
        // Win+D 再按一次或窗口很快还原：别把 Dock 继续钉在应用窗口上
        _lockOpen = false;
        _everHovered = false;
        if (_config.Settings.AutoHide || (DesktopOnly && MaximizedOnDockDisplay()))
            SetHideRequested(true, "show-desktop-cancelled");
        EnsureAnimating();
    }

    void EnsureShellVisible()
    {
        // _fullscreen 时也要跳过：全屏应用在前面时是我们主动收起的，
        // 这里每 5 秒一次"看不见就显示回来"会把 Dock 又拉出来。
        if (_hwnd == IntPtr.Zero || _launchpadOpen) return;

        // 全屏标志可能是"粘住"的：游戏退出、Win+D 显示桌面之后，前台已经不是全屏窗口，
        // 但 _fullscreen 仍为 true，于是这条守卫一直跳过，Dock 再也回不来。
        // 用结构性判据复核一次：前台既不盖满工作区、也不是我们认定的全屏窗口 → 清标志并立即恢复。
        if (_fullscreen)
        {
            if (CoversWorkArea(GetForegroundWindow()) || DetectFullscreenApp()) return;
            Log.Info("Fullscreen: stuck flag cleared by shell guard (foreground no longer fullscreen)");
            SetFullscreen(false, immediate: true);
        }
        try
        {
            bool hidden = !IsWindowVisible(_hwnd);
            if (hidden)
            {
                ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                SchedulePlace();
                Log.Info("Dock was hidden by something else: shown again");
            }
            // 每次强行 SetWindowPos 都会让分层窗口重组一遍（空闲 CPU 直接上去），只在丢了 topmost 时才重申。
            if (_dockTopmost)
            {
                long ex = (long)GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
                if (((long)ex & WS_EX_TOPMOST) == 0)
                    SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            }
            EnsurePlateTopmost();
            // 只在该显示玻璃板时拉起背板：Dock 自动收起后背板是主动隐藏的，不能定时把它空窗重新 Show 出来。
            if (_backdrop is not null && ShouldShowDock() && !IsWindowVisible(_backdrop.Handle)) _backdrop.SetVisible(true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Bringing the dock back");
        }
    }

    /// <summary>Reserves the dock's strip of its monitor and sizes this window to cover it.</summary>
    void Place()
    {
        if (_hwnd == IntPtr.Zero || _appBar is null) return;
        if (_launchpadOpen) return; // the launchpad owns the screen right now
        var settings = _config.Settings;

        var display = CurrentDisplay();
        if (_placedMonitor != IntPtr.Zero && _placedMonitor != display.Handle)
        {
            // Another monitor: give the old strip back before reserving the new one.
            _appBar.Reset();
            _stack?.Close();
            Log.Info($"Dock moved to {display.DeviceName} ({display.Bounds}, scale {display.Scale:0.##})");
        }
        _placedMonitor = display.Handle;
        _scale = display.Scale;
        // 图标解码尺寸 = 最大放大尺寸 × 屏幕缩放 × 1.15（够清晰，又不再每张多占两百多 KB）
        int iconPixels = Math.Clamp((int)Math.Ceiling(settings.MagnifiedSize * _scale * 1.15), 48, 160);
        if (iconPixels != ShellItems.IconPixels)
        {
            ShellItems.IconPixels = iconPixels;
            Log.Info($"Icons: decode size {ShellItems.IconPixels}px (magnified {settings.MagnifiedSize} DIU @ {_scale:0.##}x)");
            ReloadIconsForScale();
        }
        bool top = EdgeTop;
        _taskbarLayout = TaskbarState.LayoutFor(display);
        _taskbarYieldPx = TaskbarState.SameEdgeYieldPx(top, _taskbarLayout);
        // 左右任务栏不算同边，但水平方向要避开它的条带：Dock 的可用长度按工作区宽度算。
        int winLeft = display.Work.Left, winRight = display.Work.Right;
        if (winRight <= winLeft) { winLeft = display.Bounds.Left; winRight = display.Bounds.Right; }
        _length = (winRight - winLeft) / _scale;
        RefreshFitMetrics();
        _m = _fitMetrics ?? BuildMetrics();

        int thick = (int)Math.Ceiling(_m.WindowThickness * _scale);
        // 始终常驻（自动隐藏关、保留最大化常驻）才占工作区；仅桌面常驻不占，窗口最大化时满屏。
        // 同边任务栏已经占了一段工作区，这里把它的停靠厚度也算进 AppBar，让最大化窗口从 Dock 内侧开始。
        int reserve = 0;
        if (ReserveWorkArea)
        {
            double occupied = _m.EdgeGap + _m.PlateThickness + MusicIslandWindow.YieldGapDiu;
            reserve = _taskbarYieldPx + (int)Math.Ceiling(occupied * _scale);
        }
        _appBar.SetPosition(display.Bounds, reserve, top);

        int winTop = top
            ? display.Bounds.Top + _taskbarYieldPx
            : display.Bounds.Bottom - _taskbarYieldPx - thick;
        _windowPx = new RECT(winLeft, winTop, winRight, winTop + thick);
        // Moving an app bar notifies the other app bars, which may move and notify back.
        SyncDockTopmost();
        if (!GetWindowRect(_hwnd, out var current) || !current.Equals(_windowPx))
        {
            if (_dockTopmost)
                SetWindowPos(_hwnd, HWND_TOPMOST, _windowPx.Left, _windowPx.Top, _windowPx.Width, _windowPx.Height, SWP_NOACTIVATE);
            else
                SetWindowPos(_hwnd, IntPtr.Zero, _windowPx.Left, _windowPx.Top, _windowPx.Width, _windowPx.Height, SWP_NOACTIVATE | SWP_NOZORDER);
        }

        double w = _windowPx.Width / _scale, h = _windowPx.Height / _scale;
        _canvas.Width = w;
        _canvas.Height = h;
        _length = w;
        _thickness = h;
        UpdateFrame();
        SyncMusicIsland();
    }

    /// <summary>任务栏换了边/厚度（显示设置、Explorer 重启）时重算让位量并重新摆放。</summary>
    void RefreshTaskbarYield()
    {
        if (_hwnd == IntPtr.Zero) return;
        var layout = TaskbarState.LayoutFor(CurrentDisplay());
        int yield = TaskbarState.SameEdgeYieldPx(EdgeTop, layout);
        if (yield == _taskbarYieldPx && layout.Edge == _taskbarLayout.Edge && layout.ThicknessPx == _taskbarLayout.ThicknessPx) return;
        _taskbarLayout = layout;
        _taskbarYieldPx = yield;
        SchedulePlace();
    }

    // ───────────────────────── Running apps ─────────────────────────

    /// <summary>
    /// Re-reads the pinned list from disk. Used after "添加到拓展坞" writes a new entry, so the
    /// running dock picks it up without a restart（RebuildEntries 会顺手补建/回收图标视图）。
    /// </summary>
    void ReloadPinned()
    {
        try
        {
            var config = DockConfig.LoadOrCreate();
            if (config.IsDegradedUnsaved)
            {
                // 读不到原文件时 LoadOrCreate 会返回默认骨架：不能拿它盖掉运行中的固定项和设置。
                Log.Error(new IOException("configuration could not be read"), "Dock reload skipped");
                return;
            }
            // 原位同步到同一个 _config 和 Settings 实例上：设置窗口一直持有 _config.Settings，
            // 若在这里换掉 _config 引用，设置窗口后续改动会写进已经脱钩的旧对象。
            _config.CopyFrom(config);
            _pinned.Clear();
            foreach (var itemConfig in config.Items)
                _pinned.Add(new DockItem(itemConfig, config.AppOverrideFor(itemConfig.Target)));
            UpdatePinnedAvailability(immediate: true);
            SyncWindows();
            // 关键：不重建视图的话，改完图标样式（SetIconStyle / PickIcon）界面上什么都看不到 ——
            // 旧视图还指着旧 DockItem 的旧 ImageSource（用户："没有实际效果"）。
            RebuildEntries();
            UpdateFrame();
            EnsureAnimating();
            ReconcileMusicIsland();
            Log.Info($"Dock reloaded: {_pinned.Count} pinned item(s)");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reloading the dock from config");
        }
    }
    /// <summary>
    /// 固定项 / 文件夹的目标已经不在了（软件卸载、快捷方式变成死链、打包应用卸掉）就把它从布局里隐藏
    /// （Presence / TargetPresence 归零，带滑出动画）；目标回来时恢复显示并重解图标。配置条目保留，
    /// 所以外接盘暂时离线不会丢固定项，软件重装后图标也会自己回来。
    /// 与启动台手动条目的 <see cref="TargetProbe.Exists"/> 共用同一套判据；2 秒节流，拖拽中跳过。
    /// </summary>
    bool _pinnedProbeBusy;

    void UpdatePinnedAvailability(bool immediate = false)
    {
        if (!immediate)
        {
            if (_dragging || _pinnedProbeBusy) return;
            long clock = Environment.TickCount64;
            if (clock - _pinnedCheckAt < 2000) return;
            _pinnedCheckAt = clock;
            var snapshot = new List<(DockItem Item, bool Known)>();
            foreach (var item in _pinned.Concat(_folders))
            {
                if (item.IsGhost || item.IsStart || item.IsTrash) continue;
                snapshot.Add((item, item.IsWebApp || item.IsRunning));
            }
            if (snapshot.Count == 0) return;
            _pinnedProbeBusy = true;
            // 探测目标是否存在会碰文件系统 / 快捷方式 / shell：放后台线程，结果回 UI 线程应用
            // （固定项里可能有断开的网络路径，不能每 2 秒在 UI 线程上卡一次）。
            Task.Run(() =>
            {
                List<bool> exists;
                try
                {
                    exists = new List<bool>(snapshot.Count);
                    foreach (var (item, known) in snapshot) exists.Add(known || TargetProbe.Exists(item.Target));
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Probing pinned targets");
                    Dispatcher.BeginInvoke(new Action(() => _pinnedProbeBusy = false));
                    return;
                }
                Dispatcher.BeginInvoke(new Action(() => ApplyPinnedAvailability(snapshot, exists, immediate: false)));
            });
            return;
        }
        var all = new List<(DockItem Item, bool Known)>();
        var presentList = new List<bool>();
        foreach (var item in _pinned.Concat(_folders))
        {
            if (item.IsGhost || item.IsStart || item.IsTrash) continue;
            all.Add((item, false));
            presentList.Add(item.IsWebApp || item.IsRunning || TargetProbe.Exists(item.Target));
        }
        ApplyPinnedAvailability(all, presentList, immediate: true);
    }

    void ApplyPinnedAvailability(List<(DockItem Item, bool Known)> items, List<bool> exists, bool immediate)
    {
        _pinnedProbeBusy = false;
        bool changed = false;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i].Item;
            if (!_pinned.Contains(item) && !_folders.Contains(item)) continue;   // 探测期间列表已重载
            bool present = exists[i];
            double want = present ? 1 : 0;
            bool stateChanged = Math.Abs(item.TargetPresence - want) > 0.001;
            bool presenceChanged = immediate && Math.Abs(item.Presence - want) > 0.001;
            if (!stateChanged && !presenceChanged) continue;
            item.TargetPresence = want;
            if (immediate) item.Presence = want;
            if (stateChanged)
            {
                if (want == 0)
                {
                    if (item.Bounce.IsActive) item.Bounce.Stop(Now);
                    Log.Info($"Dock: target gone - hiding '{item.Name}' ({item.Target})");
                }
                else
                {
                    item.ReloadIcon();
                    Log.Info($"Dock: target back - showing '{item.Name}' ({item.Target})");
                }
            }
            changed = true;
        }
        if (changed && !immediate)
        {
            _backdrop?.ResetPlateWidth();
            EnsureAnimating();
        }
    }

    /// <summary>Hands every open window to the dock item of its app, creating items for unpinned apps.</summary>
    void SyncWindows()
    {
        if (_tracker is null) return;
        // 窗口列表变了：桌面/有窗口的判定必须立刻重算，不能等 AnyVisibleAppWindow 的 900ms 缓存过期，
        // 否则"关掉菜单再开一个应用"要等一秒多 Dock 才开始收（2026-11-30 用户：收得有点慢）。
        _anyWindowAt = 0;
        _maxWindowCheckAt = 0;
        foreach (var item in _pinned) item.Windows.Clear();

        foreach (var window in _tracker.Windows.OrderByDescending(w => w.LastActivated))
        {
            // 未固定的应用不进 Dock：顶部 Windows 原生任务栏已经在显示它们。
            var owner = _pinned.FirstOrDefault(p => p.Identity.Matches(window.Identity));
            if (owner is null) continue;
            owner.Windows.Add(window);
        }

        double now = Now;
        bool stoppedLaunch = false;
        foreach (var item in _pinned)
        {
            if (item.IsRunning && item.Bounce.Kind == BounceKind.Launch)
            {
                item.Bounce.Stop(now);
                stoppedLaunch = true;
            }
        }
        if (stoppedLaunch) ClearLaunchTracking();
        else CheckLaunchWindowShown();
        ReapDeadAttentionBounces(now);
        UpdatePinnedAvailability();

        RebuildEntries();
        foreach (var view in _views.Values) view.Refresh();
        EnsureAnimating();
    }

    /// <summary>The dock icon of the app that owns <paramref name="hwnd"/>, in screen pixels: where its minimize animation ends.</summary>
    RECT? MinimizeTargetFor(IntPtr hwnd)
    {
        var owner = _pinned.FirstOrDefault(i => i.Windows.Any(w => w.Handle == hwnd));
        int index = owner is null ? -1 : _entries.IndexOf(owner);
        if (index < 0 || _layout.Sizes.Length <= index) return null;
        var r = ToWindow(_layout.Starts[index], _iconBase, _layout.Sizes[index], _layout.Sizes[index]);
        return ToScreenRect(r);
    }

    void OnWindowActivated(TrackedWindow window)
    {
        SyncWindows(); // most-recently-used order changed
        RefreshForegroundGame(); // 窗口化的游戏靠这一条进出勿扰
        CheckLaunchWindowShown();
        var owner = OwnerOf(window);
        if (owner is not null && owner.Bounce.Kind == BounceKind.Attention)
        {
            Log.Info($"Bounce: attention stopped, {owner.Name} 的窗口被激活 (title={window.Title})");
            owner.Bounce.Stop(Now);
        }
    }

    bool HasBlockingBounce()
    {
        foreach (var entry in _entries)
        {
            bool attention = entry.Bounce.Kind == BounceKind.Attention && !NotifySuppressed;
            if (entry.Bounce.Kind is BounceKind.Launch || attention) return true;
        }
        return false;
    }

    bool HasLaunchBounce()
    {
        foreach (var entry in _entries)
            if (entry.Bounce.Kind == BounceKind.Launch) return true;
        return false;
    }

    void ClearLaunchTracking()
    {
        _launchRoots = null;
        _launchExeName = null;
        _launchJob?.Dispose();
        _launchJob = null;
        _launchForegroundAtClick = IntPtr.Zero;
    }

    static string? LaunchExeName(DockItem item)
    {
        string? path = item.Identity.ExePath;
        if (string.IsNullOrEmpty(path))
        {
            var target = Environment.ExpandEnvironmentVariables(item.Target);
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) path = target;
        }
        return string.IsNullOrEmpty(path) ? null : System.IO.Path.GetFileName(path);
    }

    /// <summary>
    /// 这次点启动打开的窗口出来没有：只看属于本次启动根进程树（或根 exe 本身）的窗口，
    /// 不理会同时弹出的无关窗口。提权/启动器换进程时窗口进程可能不是固定项目标本身。
    /// </summary>
    void CheckLaunchWindowShown()
    {
        if (_launchRoots is null && string.IsNullOrEmpty(_launchExeName) && _launchJob is null) return;
        if (!HasLaunchBounce()) { ClearLaunchTracking(); return; }
        var tree = ProcessTree.Take();
        uint[] jobPids = _launchJob?.ProcessIds() ?? [];
        HashSet<uint>? roots = _launchRoots;
        if (jobPids.Length > 0)
        {
            var merged = roots is null ? new HashSet<uint>() : new HashSet<uint>(roots);
            foreach (uint p in jobPids) merged.Add(p);
            roots = merged;
        }
        if (_tracker is not null)
        {
            foreach (var window in _tracker.Windows)
            {
                GetWindowThreadProcessId(window.Handle, out uint pid);
                bool match = Array.IndexOf(jobPids, pid) >= 0;
                if (!match && !tree.IsEmpty) match = tree.Matches(pid, roots, _launchExeName);
                if (!match) continue;
                StopLaunchBounces($"window appeared: {ProcessNames.Of(pid)}/{window.Title}");
                return;
            }
        }

        // 启动后前台切到一个真实应用窗口：覆盖 UWP/shell broker、单实例转发到已有进程等进程树里看不到的情况。
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != _launchForegroundAtClick)
        {
            GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid != 0 && fgPid != (uint)Environment.ProcessId)
            {
                string proc = ProcessNames.Of(fgPid);
                string cls = GetClassName(fg);
                if (!OverlayApps.IsShellHost(proc) && !OverlayApps.IsShellHostClass(cls)
                    && !proc.Equals("consent", StringComparison.OrdinalIgnoreCase)
                    && WindowRules.IsAppWindow(fg, (uint)Environment.ProcessId, true, WindowRules.MinDesktopWidth, WindowRules.MinDesktopHeight))
                {
                    StopLaunchBounces($"foreground app: {proc}/{GetWindowTitle(fg)}");
                    return;
                }
            }
        }

        // 启动器/转发进程都退出了且没留下窗口（单实例已退、启动失败等），别让呼吸挂到超时。
        if (Environment.TickCount64 - _launchStartedAt >= 500 && !tree.IsEmpty)
        {
            bool alive = jobPids.Length > 0 || tree.IsAlive(roots, _launchExeName);
            if (!alive)
            {
                StopLaunchBounces("launch process exited without a window");
                return;
            }
        }
    }

    void CheckLaunchProgress()
    {
        if (_launchRoots is null && string.IsNullOrEmpty(_launchExeName) && _launchJob is null) return;
        if (!HasLaunchBounce()) { ClearLaunchTracking(); return; }
        // Launch 呼吸期间每 120ms 刷一次窗口表：应用一露出窗口就停呼吸，不等 400ms 合并刷新。
        _tracker?.RefreshNow();
        CheckLaunchWindowShown();
    }

    void StopLaunchBounces(string reason)
    {
        double now = Now;
        bool stopped = false;
        foreach (var item in _pinned)
        {
            if (item.Bounce.Kind != BounceKind.Launch) continue;
            item.Bounce.Stop(now);
            stopped = true;
        }
        ClearLaunchTracking();
        if (!stopped) return;
        Log.Info($"Bounce: launch stopped ({reason})");
        EnsureAnimating();
    }

    /// <summary>
    /// 同一时刻只允许一个图标在弹跳/呼吸。之前各个入口各调各的 Bounce.Start，
    /// 旧的那个没人停，就会一直挂着 —— 呼吸于是显示在那个过期的图标上（用户看到"漂移到别的图标"）。
    /// </summary>
    void StartBounce(DockItem item, BounceKind kind, IntPtr sourceWindow = default, uint sourcePid = 0)
    {
        foreach (var other in _pinned)
        {
            if (!ReferenceEquals(other, item) && other.Bounce.IsActive) other.Bounce.Stop(Now);
        }
        item.Bounce.Start(kind, Now, sourceWindow, sourcePid);
    }

    /// <summary>Attention 的来源窗口还在不在：进程被任务栏“结束任务”后句柄失效（或被别的进程复用），不能干等 600s 兜底。</summary>
    static bool AttentionWindowAlive(Bouncer bounce)
    {
        if (bounce.AttentionWindow == IntPtr.Zero) return true;
        if (!IsWindow(bounce.AttentionWindow)) return false;
        if (bounce.AttentionPid == 0) return true;
        GetWindowThreadProcessId(bounce.AttentionWindow, out uint pid);
        return pid == bounce.AttentionPid;
    }

    /// <summary>应用进程已消失（窗口被销毁 / 用任务栏“结束任务”杀掉）时收掉它的通知呼吸。</summary>
    void ReapDeadAttentionBounces(double now)
    {
        foreach (var item in _pinned)
        {
            if (item.Bounce.Kind != BounceKind.Attention || AttentionWindowAlive(item.Bounce)) continue;
            Log.Info($"Bounce: attention stopped, {item.Name} 的窗口/进程已消失");
            item.Bounce.Stop(now);
        }
    }
    void OnAttentionRequested(TrackedWindow window)
    {
        // The app is already in front: nothing to call attention to.
        if (window.Handle == GetForegroundWindow()) return;
        // 打游戏勿扰：通知到此为止。既不弹呼吸，也就不会把 Dock 从收起状态拉出来
        // （见 OnRendering 里的 bouncing 判据）—— 游戏里被一条闪动的 Dock 抢视线是最要命的干扰。
        if (NotifySuppressed)
        {
            // 微信这类应用的通知一秒来好几条，日志跟着刷会把 log.txt 撑大，按 10 秒节流一条。
            if (Environment.TickCount64 - _attentionLogAt > 10_000)
            {
                _attentionLogAt = Environment.TickCount64;
                Log.Info($"DND: attention ignored <{window.Title}>");
            }
            return;
        }
        // 最小化到托盘的窗口不在任何分组里（OwnerOf 靠 Windows 列表匹配会落空），
        // 回退按身份找固定的那个图标 —— 否则托盘应用闪任务栏，Dock 一点反应都没有。
        var owner = OwnerOf(window) ?? _pinned.FirstOrDefault(p => p.Identity.Matches(window.Identity));
        if (owner is null)
        {
            // 兜底日志：Dock 里没有这个窗口的图标（扩展坞之外的程序）。闪通知不出呼吸时先看这条。
            if (Environment.TickCount64 - _attentionLogAt > 10_000)
            {
                _attentionLogAt = Environment.TickCount64;
                Log.Info($"Bounce: attention for <{window.Title}> has no dock item");
            }
            return;
        }
        if (Environment.TickCount64 - _attentionLogAt > 10_000)
        {
            _attentionLogAt = Environment.TickCount64;
            Log.Info($"Bounce: attention start, {owner.Name} (title={window.Title})");
        }
        GetWindowThreadProcessId(window.Handle, out uint sourcePid);
        StartBounce(owner, BounceKind.Attention, window.Handle, sourcePid);
        EnsureAnimating();
    }

    /// <summary>
    /// 立刻收掉所有"有新消息"的呼吸。已经挂着的 Attention 不会因为开关翻过去就自己停
    /// （它的停止条件是那个应用的窗口被激活），必须在这里主动收，否则"开了勿扰还在呼吸"。
    /// </summary>
    void StopAttentionBounces(string reason)
    {
        bool stopped = false;
        foreach (var item in _pinned)
        {
            if (item.Bounce.Kind != BounceKind.Attention) continue;
            item.Bounce.Stop(Now);
            stopped = true;
        }
        if (stopped) Log.Info($"DND: attention bounces stopped ({reason})");
        EnsureAnimating();
    }

    /// <summary>打游戏勿扰模式的唯一开关（右键菜单、全局快捷键、设置窗口都走这里）。</summary>
    void SetGameMode(bool on)
    {
        if (_config.Settings.GameMode == on) return;
        _config.Settings.GameMode = on;
        SaveConfigDelta(c => { c.Settings.GameMode = on; return true; }, "game mode");
        Log.Info($"DND: game mode {(on ? "on" : "off")}");
        if (on) StopAttentionBounces("game mode on");
        AnnounceGameMode(manual: true);
    }

    /// <summary>
    /// 用系统通知说一声"勿扰现在开没开"（右下角弹出，并留在通知中心，翻历史就能确认）。
    /// 状态一变就弹，不做限频：开和关都要立刻看得见（用户明确要求）。
    /// </summary>
    void AnnounceGameMode(bool manual)
    {
        if (!_dndAnnounceReady) { _gameNoticeTracker.Seed(NotifySuppressed); return; }
        if (!_gameNoticeTracker.ShouldNotify(manual, NotifySuppressed)) return;
        if (manual)
        {
            _gameNoticeFailures = 0;
            _noticeRetryTimer?.Stop();
        }
        SendGameModeNotice(NotifySuppressed);
    }

    void SendGameModeNotice(bool on)
    {
        string body = on ? Loc.T("On · {0}", GameModeReason()) : Loc.T("Off · notification bouncing is back");
        if (DndNotifier.Show(Loc.T("Game Mode"), body))
        {
            _gameNoticeTracker.RecordSuccess(on);
            _gameNoticeFailures = 0;
            _noticeRetryTimer?.Stop();
            return;
        }

        _gameNoticeFailures++;
        var delay = GameModeNoticeTracker.NextRetryDelay(_gameNoticeFailures);
        Log.Info(delay is null
            ? "DND toast failed; will retry on next state change"
            : $"DND toast failed; retry #{_gameNoticeFailures} in {delay.Value.TotalSeconds:0}s");
        if (delay is null) return;

        _noticeRetryTimer ??= new DispatcherTimer();
        if (!_noticeRetryHandlerAttached)
        {
            _noticeRetryTimer.Tick += OnGameNoticeRetryTick;
            _noticeRetryHandlerAttached = true;
        }
        _noticeRetryTimer.Stop();
        _noticeRetryTimer.Interval = delay.Value;
        _noticeRetryTimer.Start();
    }

    void OnGameNoticeRetryTick(object? sender, EventArgs e)
    {
        _noticeRetryTimer?.Stop();
        AnnounceGameMode(manual: false);
    }

    /// <summary>创建/刷新通知区域托盘图标（静态 MacDock 图标，不再按勿扰状态换颜色）。</summary>
    void UpdateTray()
    {
        try { _tray?.Update(AppInfo.Name); }
        catch (Exception ex) { Log.Error(ex, "Updating the tray icon"); }
    }

    void ShowTrayMenu()
    {
        long now = Environment.TickCount64;
        if (now - _trayMenuAt < 350) return; // WM_RBUTTONUP + WM_CONTEXTMENU 可能接连到达
        _trayMenuAt = now;
        var menu = new DockMenu();
        menu.Add(Loc.T("{0} Settings…", AppInfo.Name), ShowSettings);
        menu.AddSeparator();
        menu.Add(Loc.T("Quit {0}", AppInfo.Name), () => Application.Current.Shutdown());
        menu.Show(this, _hwnd, GetForegroundWindow());
    }

    /// <summary>进入勿扰的原因，写在通知第二行（用户看一眼就知道是手动还是自动识别到游戏）。</summary>
    string GameModeReason()
    {
        if (_config.Settings.GameMode) return Loc.T("turned on by hand");
        if (_fullscreen) return Loc.T("full-screen app");
        return Loc.T("game window: {0}", _gameExeName ?? Loc.T("unknown"));
    }

    /// <summary>
    /// 前台窗口是不是配置里标成"游戏"的那个 exe（<see cref="DockSettings.GameApps"/>）。
    /// 窗口化的游戏不满足 <see cref="_fullscreen"/> 的几何判据，只能按 exe 认；
    /// 而这一步要开进程、读窗口属性，所以只在前台切换 / 全屏态变化时算一次，不放进渲染帧。
    /// <paramref name="immediate"/> 为假时状态变化要稳定 1 秒才生效（Alt+Tab 路过不算）。
    /// </summary>
    void RefreshForegroundGame(bool immediate = false)
    {
        bool game = false;
        var manual = _config.Settings.GameApps;
        // 既没有 Game Bar 名册也没有手标名单时，连前台进程都不用查（这条每次切窗口都会跑）。
        if (manual.Count > 0 || GameLibrary.GameBarCount > 0)
        {
            var hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero)
            {
                var exe = AppIdentity.FromWindow(hwnd, GetClassName(hwnd) ?? "").ExePath;
                game = GameLibrary.IsGame(exe, manual);
                if (game) _gameExeName = exe is null ? null : System.IO.Path.GetFileName(exe);
            }
        }

        if (game == _gameInFront)
        {
            _gameStateKnown = true;
            _gameCandidate = game;
            _gameDebounce.Stop();
            return;
        }

        if (!immediate && _gameStateKnown && game != _gameCandidate)
        {
            // 先记成候选：1 秒后 _gameDebounce 再判一次，期间切走就作废（不弹通知）
            _gameCandidate = game;
            _gameDebounce.Stop();
            _gameDebounce.Start();
            return;
        }

        _gameDebounce.Stop();
        _gameCandidate = game;
        _gameStateKnown = true;
        _gameInFront = game;
        Log.Info($"DND: game window {(_gameInFront ? "in front" : "left")}");
        if (_gameInFront && _config.Settings.GameModeAuto) StopAttentionBounces("game window in front");
        AnnounceGameMode(manual: false);
    }

    /// <summary>一个 Dock 项对应的 exe（运行中的游戏也能靠它进/出游戏名单）。文件夹、启动台返回 null。</summary>
    static string? GameExeOf(DockItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Identity.ExePath)) return item.Identity.ExePath;
        var target = Environment.ExpandEnvironmentVariables(item.Target ?? "");
        return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null;
    }

    DockItem? OwnerOf(TrackedWindow window) =>
        _pinned.FirstOrDefault(i => i.Windows.Contains(window));

    /// <summary>Pinned apps, then (if any) the separator and the running unpinned apps.</summary>
    void RebuildEntries()
    {
        _entries.Clear();
        _entries.AddRange(_pinned);
        // No separator slots: the old vertical rules and the wide gaps they reserved are gone.
        _entries.AddRange(_folders);
        _entries.Add(_trash);

        foreach (var gone in _views.Keys.Where(k => !_entries.Contains(k)).ToList())
        {
            _views[gone].RemoveFrom(_canvas);
            _views.Remove(gone);
        }
        foreach (var item in _entries)
        {
            if (_views.ContainsKey(item)) continue;
            var view = new DockItemView(item);
            view.AddTo(_canvas);
            view.SetAnimatedScaling(_iconsAnimating);   // 新建的图标跟上当前的采样模式
            _views.Add(item, view);
        }
        if (_pressed is not null && !_entries.Contains(_pressed)) _pressed = null;

        // 图标数量变了才允许玻璃窗口收回实际宽度（放大/呼吸期间的宽度变化不回缩，见 ResetPlateWidth）。
        if (_entries.Count != _entryCount)
        {
            _entryCount = _entries.Count;
            _backdrop.ResetPlateWidth();
        }
    }

    // ───────────────────────── Frame ─────────────────────────

    void EnsureAnimating()
    {
        if (_animating) return;
        _animating = true;
        _lastTick = Now;
        CompositionTarget.Rendering += OnRendering;
    }

    void OnRendering(object? sender, EventArgs e)
    {
        double now = Now;
        double dt = Math.Clamp(now - _lastTick, 0, 0.05);
        _lastTick = now;
        ReapDeadAttentionBounces(now);

        // 指针停在 Start（启动台）上或其左侧板边时整排都不放大：Start 自身固定，旁边图标也不跟着放大。
        // 用静止几何 `OverFixed` 判断，不用随放大动画变化的命中结果，否则指针在左缘会放大/静止来回抖。
        bool pointerOnStart = _hovered && _pointer is double hoverPtr && _layout.OverFixed(hoverPtr);
        double magnifyTarget = _hovered && !pointerOnStart && _hide < 0.02 && !_menuOpen && !_dragging && !_launchpadOpen ? 1 : 0;
        _magnify = Approach(_magnify, magnifyTarget, dt, magnifyTarget > _magnify ? 0.045 : 0.075);
        // 顶部呼吸的平滑：Bounce 是条抛物线，直接把原始值喂给布局，相邻图标每帧都会跳一下，
        // 而且 pointer 跟着跳会让整排左右晃。这里先指数逼近成 _breath / _breathPtr 再交给帧。
        // 只要还有图标在跳（Launch 启动中 / Attention 有通知），就让中心图标一直呼吸，
        // 不用 Bounce 的"三下停一下"节奏（那个节奏留给人眼去找，太碎）。周期 1.9 秒的正弦，
        // 幅度 0.62±0.38，也就是 24%~100%，_breath 本身就是 0..1 的放大系数。
        double breathTarget = 0, ptrTarget = _breathPtrSet ? _breathPtr : (_length > 0 ? _length / 2 : 0);
        {
            bool anyBouncing = false;
            for (int i = 0; i < _entries.Count; i++)
            {
                // 必须先推一次 Offset：Bouncer 在 Stop() 之后是靠 Offset 内部把 Kind 清成 None
                // （等当前这一下跳完）。呼吸改成正弦后不再逐帧读 Offset，不推它的话
                // "窗口已经调到前台了" Kind 还挂着 Attention，呼吸就永远停不下来。
                _entries[i].Bounce.Offset(now);
                if (!_entries[i].Bounce.IsActive) continue;
                // 勿扰期间 Attention 不算"在跳"：万一有漏网的那个图标挂了通知，也不让它带着呼吸。
                if (NotifySuppressed && _entries[i].Bounce.Kind == BounceKind.Attention) continue;
                anyBouncing = true;
                if (i < _layout.Starts.Length) ptrTarget = _layout.Starts[i] + _layout.Sizes[i] / 2;
            }
            // 用 macOS Dock 弹跳的实测关键帧（23 点 / 120fps / 峰值 128）当呼吸曲线，
            // 正弦是"匀速呼吸"、没有弹的重量感；这条是"弹一下 + 轻颤一下"。
            // Apple 文档里 informationalRequest 只弹 1 秒，这里按用户要求循环播放。
            // ±10% 的 attention pulse 配套曲线：三角波过 smoothstep，等价 easeInOut，
            // 周期 900ms（animate_kit 的 PulseAnimation 默认值）。
            // 之前用的 Dock 弹跳关键帧是给"位移"设计的，套到缩放上会显得跳动。
            if (anyBouncing && !_launchpadOpen)
            {
                double phase = now / 0.9;
                phase -= Math.Floor(phase);
                double tri = 1 - Math.Abs(2 * phase - 1);
                breathTarget = tri * tri * (3 - 2 * tri);
            }
        }
        if (breathTarget > 0) _breathPtrSet = true;
        _breath = Approach(_breath, breathTarget, dt, 0.05);
        _breathPtr = Approach(_breathPtr, ptrTarget, dt, 0.06);

        // 缩放进行中才换采样模式：静止帧保持高质量（图标要锐），过渡帧用线性（Fant 重采样是官方
        // 点名的掉帧主因）。观感不变，省的是每帧对每个放大图标的整图重采样。
        bool iconsAnimating = Math.Abs(_magnify - magnifyTarget) > 0.001 || _breath > 0.004;
        if (iconsAnimating != _iconsAnimating)
        {
            _iconsAnimating = iconsAnimating;
            foreach (var view in _views.Values) view.SetAnimatedScaling(iconsAnimating);
        }
        // 有应用正在启动（Launch 跳）或有通知（Attention 跳）时不要收起：
        // 前者是"点了图标、鼠标一移开 Dock 就藏了，看不到启动过程"，
        // 后者是"有通知时只让图标在跳、Dock 藏着根本看不见"。
        bool bouncing = HasBlockingBounce();
        // （下面还有一处 busy 表示动画忙，别重名）
        // 无窗口（桌面）时的收起策略 —— 用户要的是：
        //   · 默认仍然收起
        //   · 但只要手动把它呼出来过一次，就锁住保持展开，移开鼠标也不收回
        //     （桌面上没有别的入口，收回去等于让用户再摸一次顶边）
        //   · 一旦出现窗口，解锁，恢复正常自动隐藏
        //
        // 判据用 _hideRequested 而不是 _hide：_hideRequested 变 false 就代表"用户要它显示"，
        // 用 _hide 的中间值会在动画途中反复触发。
        // "桌面上有没有窗口"直接枚举屏幕上的可见顶层窗口。
        //
        // 不能只看 _pinned：那是 Dock **追踪到的**窗口列表，扩展到 Dock 之外运行的程序
        // （UWP、全屏游戏、从别处启动的进程）不会进来，Dock 会误以为在桌面、不收起。
        // 也不能只看前台窗口类名：XamlExplorerHostIslandWindow_WASDK 是 Win11 的 shell 宿主，
        // 开始菜单、通知中心、任务栏交互时都是它在前台，白名单一放进去 onDesktop 就恒为 true。
        bool onDesktop = !AnyVisibleAppWindow();
        _onDesktop = onDesktop;
        // 锁定条件必须带 _everHovered：启动时 SlideInAtStartup 会把 _hideRequested 置成
        // false（要播滑入动画），只看它的话一开机就把 Dock 锁成常驻、再也不收起。
        if (_hovered) _everHovered = true;
        bool desktopOnly = DesktopOnly;
        // 应用窗口一出现就清桌面锁：即使托盘/开始菜单还挂着（从托盘启动应用时，窗口出现后
        // 托盘浮层可能还会停留一会儿），Dock 也应立即收起，不能等托盘关闭（用户 2026-12-20：
        // “能收回是能 但是是等系统托盘最小化之后”）。
        if (!onDesktop) { _lockOpen = false; _everHovered = false; }
        else if (_everHovered && !_hideRequested) _lockOpen = true;

        bool desktopMaximized = desktopOnly && MaximizedOnDockDisplay();
        if (desktopOnly)
        {
            // 仅桌面常驻：普通窗口不收起（Dock 直接浮在窗口上），只有最大化窗口出现才收起；
            // 最大化消失/还原后自动回来，不需要用户碰边缘。
            if (desktopMaximized && !_wasDesktopMaximized && !_hovered) SetHideRequested(true, "maximized-window");
            else if (!desktopMaximized && (_hideRequested || _wasDesktopMaximized)) SetHideRequested(false, "desktop-visible");
            if (!desktopMaximized) _lockOpen = false;
        }
        _wasDesktopMaximized = desktopMaximized;
        if (desktopOnly)
        {
            if (!desktopMaximized)
            {
                _edgeForceTopmost = false;
                _desktopExitTopmost = false;
            }
            ApplyDockTopmost(_edgeForceTopmost || _desktopExitTopmost);
        }

        // 回到桌面（Win+D / 点击显示桌面 / 最后一个窗口最小化或关闭）：Dock 和灵动岛显示出来并保持桌面展开。
        if (onDesktop && !_wasOnDesktop && _config.Settings.AutoHide && !_launchpadOpen)
        {
            _lockOpen = true;
            _hideTimer.Stop();
            _revealTimer.Stop();
            if (_hideRequested) SetHideRequested(false, "desktop-return");
            Log.Info("Desktop returned: surfacing Dock + island");
        }

        // 在桌面上用系统菜单（桌面右键/开始菜单/托盘）时 Dock 是"被按住"的；菜单关掉后仍应留在桌面上，
        // 不能因为 hold 结束就按普通规则收走（用户：点「刷新」菜单一关 Dock 就收了）。
        // 只在 Dock 本来就在屏上时上锁；已收起的不要因此弹出来。
        if (onDesktop && _systemUiOpen && _hide < 0.5) _lockOpen = true;

        // 桌面锁只看得到结果看不出来路，出了问题只能靠猜（2026-12-13：挂件窗冒充应用窗口，锁一直不开）。
        // 状态一变记一行，日志里能直接读出四个判据。
        if (!_desktopProbeLogged)
        {
            _desktopProbeLogged = true;
            Log.Info($"Desktop at startup: onDesktop={onDesktop}"
                     + (onDesktop ? "" : $" blocker={WindowRules.Describe(_anyWindowHwnd)}"));
        }
        if (_lockOpen != _lockOpenLogged)
        {
            _lockOpenLogged = _lockOpen;
            Log.Info($"Desktop lock: {(_lockOpen ? "on" : "off")} (onDesktop={onDesktop}, everHovered={_everHovered}, hideReq={_hideRequested})"
                     + (onDesktop ? "" : $" blocker={WindowRules.Describe(_anyWindowHwnd)}"));
        }

        // 口径（用户 2026-11-30）：任何应用窗口一打开，Dock 立即收起；鼠标还停在 Dock 上时先不动，
        // 否则会从光标底下抽走。任务栏托盘 / Win 键菜单 / 桌面空白处右键只在**桌面上**按住 Dock；
        // 托盘里启动应用后窗口一出现就照常收起，不等托盘浮层关闭。
        // 自己的右键菜单/拖拽期间也不能收：指针在菜单上（不在 Dock 里）时会被误判成"鼠标离开了"。
        // 只在"桌面 → 有应用窗口"的那一次转变上直接请求收起；不要每帧按"指针不在 Dock 上"强制收，
        // 否则鼠标在 Dock 边缘抖动会反复收/放（用户："拓展坞本身会卡"）。
        bool appWindowOpen = !onDesktop;
        // 只在“桌面 → 有应用窗口”的那一次转变上请求收起；原来写成 !_wasOnDesktop 会在窗口开着时
        // 每帧重新请求收起：指针离开岛/卡片后不等 _hideTimer 停留保护就立刻开始收起。
        // 不要求 !_systemUiOpen：从任务栏托盘/开始菜单启动应用时，窗口出现那一刻系统菜单还挂着，
        // 如果跳过这次转变，等菜单 400ms 后关掉时 _wasOnDesktop 已经变成 false，就再也没人请求收起。
        if (appWindowOpen && _wasOnDesktop)
        {
            CheckLaunchWindowShown();
            bouncing = HasBlockingBounce();
            if (_config.Settings.AutoHide && !_hovered)
                SetHideRequested(true, "window-open");
        }
        _wasOnDesktop = onDesktop;

        // 渲染帧里再兜一道：只要指针压着岛，正在进行的收起请求当场撤销（不等 80/120ms 探针）。
        if (_hideRequested && IslandHoldsDockNow()) HoldDockForIsland();

        // 该不该收：通知/启动的呼吸优先于普通窗口（"有应用窗口就收"不能盖过通知）；
        // 其余情况按自动隐藏请求（指针离开 Dock 后 HideDelayMs 停留保护才会置位，边缘抖动有缓冲）。
        bool forceDesktopOnlyHide = desktopOnly && desktopMaximized && !EdgeRevealAllowed;
        bool wantHide = !bouncing && !_menuOpen && !_dragging && (_hideRequested || forceDesktopOnlyHide);
        double hideTarget = 0;
        if (wantHide && !_lockOpen)
        {
            // 系统 UI（托盘/开始菜单/桌面右键菜单）只在桌面上按住 Dock：已经在屏上就别收；
            // 已经收了一半以上的就让它收完，别为了让例外成立又把它弹出来（那也是一次"闪动"）。
            // 有应用窗口时（例如刚从托盘启动）不再被系统 UI 拖住，立即收起。
            hideTarget = (_systemUiOpen && onDesktop) ? (_hide >= 0.5 ? 1 : 0) : 1;
        }
        // Exponential Approach used to jump from rest straight to maximum velocity: it retracted
        // ~22% of the travel in the first frame and felt abrupt next to the island's 0.45s spring.
        // Now both directions are critically damped springs: reveal 0.22s (keeps edge response snap),
        // hide 0.45s (starts from rest, settles over roughly the same time as the island).
        _hideSpring.Target = hideTarget;
        _hideSpring.Response = hideTarget == 1 ? RetractResponse : RevealResponse;
        _hideSpring.DampingRatio = 1.0;
        _hideSpring.Step(dt);
        _hide = Math.Clamp(_hideSpring.Value, 0, 1);

        bool busy = false;
        foreach (var item in _entries)
        {
            item.Presence = Approach(item.Presence, item.TargetPresence, dt, 0.09);
            busy |= item.Presence != item.TargetPresence || item.Bounce.IsActive;
        }
        if (_pinned.RemoveAll(p => p.IsGhost && p.Presence == 0 && p.TargetPresence == 0)
            + _folders.RemoveAll(p => p.IsGhost && p.Presence == 0 && p.TargetPresence == 0) > 0)
        {
            RebuildEntries();
            busy = true;
        }

        UpdateFrame();
        // Shared top-edge stage: drive the island's downward yield from the same _hide spring that
        // moves the Dock, plus a short critically damped extra offset when a real hover label appears.
        UpdateMusicIslandDockYield();
        UpdateEmbeddedIslandState();
        // 岛刚露出来（例如覆盖模式 Dock 露出时）立即复核一次置顶，不等 120ms tick，别被置顶窗口压住。
        bool islandShownNow = _musicIsland is { IsShown: true };
        if (islandShownNow && !_islandWasShown) EnsureMusicIslandOnTop();
        _islandWasShown = islandShownNow;

        // 用容差而不是精确相等：_hide / _magnify 是 Approach 指数逼近出来的浮点值，
        // 差个 1e-9 就永远判不相等，渲染循环会 60fps 空转（实测空闲 CPU 1.8%）。
        if (!busy
            && Math.Abs(_magnify - magnifyTarget) < 0.001
            && Math.Abs(_hide - hideTarget) < 0.001)
        {
            CompositionTarget.Rendering -= OnRendering;
            _animating = false;
        }
    }

    /// <summary>Exponential ease towards the target; snaps when close enough.</summary>
    static double Approach(double current, double target, double dt, double tau)
    {
        double next = current + (target - current) * (1 - Math.Exp(-dt / tau));
        return Math.Abs(target - next) < 0.002 ? target : next;
    }

    void UpdateFrame()
    {
        if (_hwnd == IntPtr.Zero || _length <= 0) return;
        RefreshFitMetrics();

        // 图标元素按"放大到最大"的尺寸固定，动画只改变换矩阵（否则每帧都要重新 Measure 位图）。
        foreach (var view in _views.Values) view.SetIconBase(_m.MaxSize);

        _slots.Clear();
        foreach (var item in _entries) _slots.Add(new DockSlot(item.Kind == DockItemKind.App, item.Presence, item.IsStart));
        // 悬停用 smoothui 那套（_pointer / _magnify）；呼吸作为第二组 bump 传进去。
        // 呼吸传的是**图标索引**而不是坐标：坐标来自上一帧放大后的 Starts，和布局内部的
        // 静止坐标系差得远，Falloff 会直接归零（表现就是"呼吸完全看不到"）。
        int breatheIndex = -1;
        if (_breath > 0.004)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Bounce.IsActive) breatheIndex = i;   // 不 break：多个残留时以最新的为准
            }
        }
        _layout.Compute(_m, _slots, _length,
            _pointer, _magnify, 1, 1,          // 鼠标悬停
            // 呼吸：B 是中心，A/C 只轻轻跟一点，再往外一律不动。
            // Range = IconSize * 2.6 = 83.2 DIU，系数 0.8692 → 半径 72.3 DIU：一格中心距 37.44
            // 落在 Falloff ≈ 0.472 → 两侧幅度 8.5%（B 仍是 18%）；第二格 74.88 恰在半径外，不参与。
            //
            // 幅度不能再按"每次 +5%"那样挤牙膏了。幅度只有 5.4%（32 × 5.4% × 1.5 = 2.6 设备像素）
            // 时，一次完整呼吸的尺寸变化还不到 3 个像素，人眼读不出"在放大"，只看到边缘在亚像素
            // 之间抽动 —— 而且分层窗口的整窗重绘把帧率压在 ~32fps，每帧只挪 0.2px，这就是用户报的
            // "两侧图标呼吸发抖"。跨过设备像素门槛（现在约 4.1px）之后，邻居看到的才是呼吸本身。
            breatheIndex, _breath, 0.8692);
        _breathe = _breath * _m.IconSize;

        _hoverIndex = -1;
        if (_hovered && _pointer is double p && _hide < 0.02 && !_menuOpen && !_dragging)
        {
            int i = _layout.ItemAt(p);
            if (i >= 0 && _entries[i].Kind == DockItemKind.App && _entries[i].TargetPresence > 0) _hoverIndex = i;
        }

        double now = Now;
        double slide = _hide * (_m.EdgeGap + _m.PlateThickness + 6);
        double iconBase = _m.EdgeGap + _m.Pad - slide;
        _iconBase = iconBase;
        double dot = _m.DotSize;
        double dotV = _m.EdgeGap + (_m.Pad - dot) / 2 - slide;

        // 板高恒定：app bar 预留的就是这个高度，跟着图标长高就会压到上方窗口（用户报的"一点点重叠"）。
        // 放大时图标往玻璃板上方探出来 —— 这才是 macOS 的样子。
        _plateThickness = _m.PlateThickness;

        for (int i = 0; i < _entries.Count; i++)
        {
            var item = _entries[i];
            double start = _layout.Starts[i], size = _layout.Sizes[i];
            var view = _views[item];
            if (item.Kind == DockItemKind.Separator)
            {
                // A crisp one-pixel line across 60% of the plate height, as between the pinned and the running apps.
                double x = Math.Round((start + size / 2) * _scale) / _scale;
                double inset = _plateThickness * 0.2;
                view.Arrange(ToWindow(x, _m.EdgeGap + inset - slide, 1 / _scale, _plateThickness - 2 * inset),
                    Rect.Empty, item.Presence);
                continue;
            }
            if (_dragging && item == _dragItem)
            {
                double sz = _m.IconSize;
                double maxV = _thickness - sz; // keep the icon and its label in the window
                _dragRect = ToWindow(_dragU - _dragFracU * sz, Math.Min(_dragV - _dragFracV * sz, maxV), sz, sz);
                view.Arrange(_dragRect, new Rect(0, 0, 0, 0), 1);
                continue;
            }
            view.Arrange(
                ToWindow(start, iconBase, size, size),
                ToWindow(start + (size - dot) / 2, dotV, dot, dot),
                item.Presence);
        }

        UpdatePlate(slide);
        UpdateHitZone();
        UpdateLabel(iconBase);
        // 这一帧图标、标签、阴影可能有挪动：玻璃背后的探测下一次只对基线（板外面那一圈也有我们自己的像素）。
        GlassMaterial.NoteOwnChange();
    }


    void UpdatePlate(double slide)
    {
        // 板在屏幕上的**静止**矩形：收起/展开的位移交给玻璃窗口内部的变换，窗口尺寸一帧都不变。
        // 以前是把板按 slide 压扁再逐帧 SetWindowPos 一个更小的窗口 —— 分层窗口每改一次尺寸都要
        // 重建整块表面，那就是收起动画不丝滑、还顺带在屏幕边上留残影的原因。
        double v0 = _m.EdgeGap;
        double v1 = _m.EdgeGap + _plateThickness;
        // Same single visibility predicate as ApplyVisibility: in particular, never re-show the glass
        // when the Dock stepped aside for a native taskbar occupying the same edge.
        bool visible = ShouldShowDock() && v1 - slide > 0.5;
        if (visible)
        {
            // 顶部呼吸：底板高度不动，只让它在左右方向跟着张一点（左右有空间）。
            // 系数 0.36466 = 0.35 × 1.05³ × 0.9：三次各 +5% 之后用户要求板张开缩小 10%。
            double grow = _breathe * 0.36466;
            var r = ToWindow(_layout.PlateStart - grow, v0, (_layout.PlateEnd - _layout.PlateStart) + grow * 2, v1 - v0);
            var bounds = ToScreenRect(r);
            // 玻璃、1px 描边、三层阴影现在都由 BackdropWindow 画，一次调用排完 —— 三者只有一次
            // 可见性切换，DWM 合成不可能只画出阴影而漏掉玻璃（那正是"屏幕上留一条黑边"的成因）。
            // 拖动中被拖图标的槽位会关闭、板随之缩窄，这时候不画边缘：差一帧就会露出半截深色。
            _backdrop.SetPlate(bounds, (int)Math.Round(_m.PlateRadius * _scale), !_dragging, slide, !EdgeTop);
        }
        else
        {
            _backdrop.SetPlate(default, 0, false, 0, !EdgeTop);
        }
        if (visible && !_plateShown)
        {
            EnsurePlateTopmost();
            // 板出来了：液态副本马上截一张（也给出底座亮度）。
            _backdrop.RefreshGlass();
        }
        _plateShown = visible;
        _backdrop.SetVisible(visible);
    }

    /// <summary>有窗口切到前台 / 开关 / 最小化 / 被拖动：板在屏幕上时让液态副本跟着走。</summary>
    void OnBackdropChanged()
    {
        if (_plateShown) _backdrop.RefreshGlass();
    }

    /// <summary>有窗口被拖动 / 缩放，可能正从板背后经过：同上。</summary>
    void OnBackdropMoved() => OnBackdropChanged();

    /// <summary>
    /// 玻璃两扇窗的置顶兜底。它们是一条 owner 链：背板（owner）→ 主窗口（见构造函数与
    /// <see cref="BackdropWindow"/>）。主窗口只重申它自己的 topmost，带不动 owner；一旦被外部的
    /// HWND_NOTOPMOST 降成普通窗口（截图脚本干过），背板就落到激活的应用窗口后面 —— 图标还在、玻璃板
    /// 整块不见；桌面上没窗口时它照样露出来，所以平时发现不了（2026-12-18 用户截图：图标四周像素和
    /// 背后窗口完全一样）。外部对链头做 HWND_NOTOPMOST 时整条链一起掉，所以两个都查、从链头开始补。
    /// 和主窗口一样只在真丢了置顶时才动手，不做任何"是否被盖住"的采样（那段的教训见 _fullscreenCheck 处注释）。
    /// </summary>
    void EnsurePlateTopmost()
    {
        if (_hwnd == IntPtr.Zero || !_dockTopmost || _launchpadOpen) return;
        bool mainLost = ((long)GetWindowLongPtr(_hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0;
        IntPtr plate = _backdrop?.Handle ?? IntPtr.Zero;
        bool plateLost = plate != IntPtr.Zero && ((long)GetWindowLongPtr(plate, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0;
        if (!mainLost && !plateLost) return;
        uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
        if (plateLost) SetWindowPos(plate, HWND_TOPMOST, 0, 0, 0, 0, flags);
        // owner 被提到置顶带最前面，主窗口（它的被拥有窗口）要回到它上面
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
        Log.Info(plateLost ? "Backdrop: topmost restored" : "Dock: topmost restored");
    }

    void UpdateHitZone()
    {
        double top = _m.EdgeGap + _plateThickness;
        if (_hovered || _magnify > 0.001)
        {
            double tallest = _layout.Sizes.Length > 0 ? _layout.Sizes.Max() : _m.IconSize;
            // 只比板沿多留 4 DIU：岛让位后紧贴在板/图标下方 5.4 DIU，命中区不能探进岛顶把点击吞掉。
            top = Math.Max(top, _m.EdgeGap + _m.Pad + tallest + 4);
        }
        // 命中区跟着收起滑移收缩：Dock 快收完时如果仍按整块高度算，透明命中区会伸到灵动岛
        // 所在的位置，指针在岛上移动就可能误触发 hover → Dock 滑出又秒滑回去。
        double slide = _hide * (_m.EdgeGap + _m.PlateThickness + 6);
        double visibleTop = top - slide;
        if (visibleTop <= 2)
        {
            // Hidden: a thin strip on the screen edge brings the dock back.
            // 只盖住玻璃板那一段（RestPlateStart..RestPlateEnd），左右两侧的空白不触发 ——
            // 之前铺满整条顶边，鼠标推到屏幕角落也会把 Dock 拽出来，太吵。
            // 这一段的宽度 = 图标总宽 + 两侧 SidePad，比内容稍宽，容错够用。
            _zone = (_layout.RestPlateStart, _layout.RestPlateEnd, 0, 2);
        }
        else
        {
            _zone = (_layout.PlateStart, _layout.PlateEnd, 0, visibleTop);
        }

        var r = ToWindow(_zone.U0, _zone.V0, _zone.U1 - _zone.U0, _zone.V1 - _zone.V0);
        Canvas.SetLeft(_hitArea, r.X);
        Canvas.SetTop(_hitArea, r.Y);
        bool hiddenStrip = visibleTop <= 2;
        bool allowHit = EdgeRevealAllowed || !hiddenStrip;
        _hitArea.IsHitTestVisible = allowHit;
        _hitArea.Width = allowHit ? Math.Max(0, r.Width) : 0;
        _hitArea.Height = allowHit ? Math.Max(0, r.Height) : 0;
    }

    void UpdateLabel(double iconBase)
    {
        if (_dragging)
        {
            if (!_dragRemove)
            {
                _label.Visibility = Visibility.Collapsed;
                return;
            }
            _labelText.Tag = null;
            _labelText.Text = Loc.T("Remove");
            _label.Visibility = Visibility.Visible;
            _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var need = _label.DesiredSize;
            Canvas.SetLeft(_label, Math.Round(Math.Clamp(_dragRect.X + _dragRect.Width / 2 - need.Width / 2, 0, Math.Max(0, _canvas.Width - need.Width))));
            Canvas.SetTop(_label, Math.Round(Math.Max(0, _dragRect.Y - need.Height - 6)));
            return;
        }
        int i = _hoverIndex;
        // When the top Dock and the music island coexist, simply suppress the hover app-name bubble.
        // No extra island displacement / clearance spring: the island yields only to plate + icons.
        if (i < 0 || _hide > 0.02 || _menuOpen || _entries[i].Bounce.IsActive
            || (EdgeTop && _musicIsland is { IsShown: true }))
        {
            _label.Visibility = Visibility.Collapsed;
            return;
        }

        var item = _entries[i];
        if (!ReferenceEquals(_labelText.Tag, item))
        {
            _labelText.Tag = item;
            _labelText.Text = item.Name;
        }
        _label.Visibility = Visibility.Visible;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _label.DesiredSize;

        double center = _layout.Starts[i] + _layout.Sizes[i] / 2;
        double beyond = iconBase + _layout.Sizes[i] + 10;
        double x = Math.Clamp(center - size.Width / 2, 4, Math.Max(4, _length - size.Width - 4));
        double y = EdgeTop ? beyond : _thickness - beyond - size.Height;
        y = Math.Clamp(y, 4, Math.Max(4, _thickness - size.Height - 4));
        _label.Opacity = 1;
        Canvas.SetLeft(_label, Math.Round(x));
        Canvas.SetTop(_label, Math.Round(y));
    }

    /// <summary>Dock space (u along the edge, v inward from it) to window coordinates; bottom Dock mirrors vertically.</summary>
    Rect ToWindow(double u, double v, double lengthU, double lengthV) =>
        EdgeTop ? new Rect(u, v, lengthU, lengthV) : new Rect(u, _thickness - v - lengthV, lengthU, lengthV);

    (double U, double V) ToDock(Point p) => EdgeTop ? (p.X, p.Y) : (p.X, _thickness - p.Y);

    /// <summary>
    /// Dock 空间（DIP）的矩形 → 屏幕像素矩形。原来三处各写一遍同样的四行换算
    /// （最小化动画落点、玻璃板、图标栈锚点），收成一处。
    /// </summary>
    RECT ToScreenRect(Rect r) => new RECT(
        _windowPx.Left + (int)Math.Round(r.Left * _scale),
        _windowPx.Top + (int)Math.Round(r.Top * _scale),
        _windowPx.Left + (int)Math.Round(r.Right * _scale),
        _windowPx.Top + (int)Math.Round(r.Bottom * _scale));

    bool InZone(double u, double v) =>
        u >= _zone.U0 && u <= _zone.U1 && v >= _zone.V0 - 1 && v <= _zone.V1;

    /// <summary>The app icon under the pointer, if any.</summary>
    DockItem? AppAt(MouseEventArgs e)
    {
        var (u, v) = ToDock(e.GetPosition(_canvas));
        if (!InZone(u, v) || _hide > 0.02) return null;
        int i = _layout.ItemAt(u);
        return i >= 0 && _entries[i].Kind == DockItemKind.App && _entries[i].TargetPresence > 0 ? _entries[i] : null;
    }

    // ───────────────────────── Input ─────────────────────────

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(_canvas);
        var (u, v) = ToDock(pos);
        if (_pressed is { Pinned: true, IsStart: false } && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_dragging && (Math.Abs(pos.X - _pressPos.X) >= 5 || Math.Abs(pos.Y - _pressPos.Y) >= 5)) BeginDrag(u, v);
            if (_dragging)
            {
                UpdateDrag(u, v);
                return;
            }
        }
        if (!InZone(u, v) && _pressed is null)
        {
            SetHovered(false);
            return;
        }

        SetHovered(true);
        if (_hide < 0.99) _pointer = u;
        // The mouse reports far more often than the screen refreshes: lay out once per frame.
        EnsureAnimating();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_pressed is null) SetHovered(false);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var item = AppAt(e);
        if (item is null) return;

        // The dock never takes focus, so this is still the app the user was working in.
        _foregroundAtPress = GetForegroundWindow();
        _startOpenAtPress = item.IsStart && StartMenu.IsOpen(_foregroundAtPress);
        _pressed = item;
        _pressPos = e.GetPosition(_canvas);
        _views[item].SetPressed(true);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_pressed is null) return;

        var pressed = _pressed;
        _pressed = null;
        if (_views.TryGetValue(pressed, out var view)) view.SetPressed(false);
        ReleaseMouseCapture();

        if (_dragging) FinishDrag(pressed, e.GetPosition(_canvas));
        else if (AppAt(e) == pressed) OnItemClicked(pressed);
        else SetHovered(false);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        // Middle click opens a new window / instance, as on the taskbar.
        if (e.ChangedButton == MouseButton.Middle && AppAt(e) is { } item)
        {
            Launch(item);
            e.Handled = true;
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        _foregroundAtPress = GetForegroundWindow();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        var (u, v) = ToDock(e.GetPosition(_canvas));
        if (!InZone(u, v) || _hide > 0.02) return;

        var item = AppAt(e);
        if (item is { IsStart: true })
        {
            // As on the Windows Start button.
            StartMenu.ShowQuickLinkMenu();
            e.Handled = true;
            return;
        }

        if (item is null) return;
        var menu = BuildItemMenu(item);
        menu.Closed += () =>
        {
            _menuOpen = false;
            if (!IsMouseOver) SetHovered(false);
            EnsureAnimating();
        };
        _menuOpen = true;
            // 菜单让开玻璃板：顶部 Dock 往下弹，底部 Dock 往上弹。
            var plate = ToScreenRect(ToWindow(0, _m.EdgeGap, _length, _m.PlateThickness));
            int avoidTop = EdgeTop ? plate.Bottom + 6 : int.MinValue;
            int avoidBottom = EdgeTop ? int.MinValue : plate.Top - 6;
            menu.Show(this, _hwnd, _foregroundAtPress, avoidTop, avoidBottom);
        EnsureAnimating();
        e.Handled = true;
    }

    // ───────────────────────── Editing the dock ─────────────────────────

    void BeginDrag(double u, double v)
    {
        var item = _pressed!;
        int i = _entries.IndexOf(item);
        if (i < 0) return;
        double size = Math.Max(1, _layout.Sizes[i]);
        _dragFracU = Math.Clamp((u - _layout.Starts[i]) / size, 0, 1);
        _dragFracV = Math.Clamp((v - _iconBase) / size, 0, 1);
        _dragItem = item;
        _dragging = true;
        _dragRemove = false;
        _views[item].SetPressed(false);
        _views[item].SetTopmost(true);
        EnsureAnimating();
    }

    void UpdateDrag(double u, double v)
    {
        var item = _dragItem!;
        _dragU = u;
        _dragV = v;
        _pointer = u;
        // 拖出移除的判据：纵向要离开玻璃板足够远，横向要拖出 Dock 的左右边界。
        // 只用纵向时，顶部 Dock 下方还有一百多 DIU 的窗口空白，"稍微拖一点就被移除"；
        // 只放宽纵向又会让"往左右拖出去"判不出来 —— 两个方向都得看。
        double outV = _m.EdgeGap + _m.PlateThickness + _m.IconSize * 1.4;
        bool remove = v > outV || u < -_m.IconSize || u > _length + _m.IconSize;
        if (remove != _dragRemove)
        {
            // Out of the dock its slot closes up; back in, it opens again.
            _dragRemove = remove;
            item.TargetPresence = remove ? 0 : 1;
            EnsureAnimating();
        }
        if (!remove) MovePinnedTo(item, u);
        UpdateFrame();
    }

    void FinishDrag(DockItem item, Point pos)
    {
        bool remove = _dragRemove;
        _dragging = false;
        _dragRemove = false;
        _dragItem = null;
        if (_views.TryGetValue(item, out var view)) view.SetTopmost(false);
        item.TargetPresence = 1;
        if (remove)
        {
            Puff(new Point(_dragRect.X + _dragRect.Width / 2, _dragRect.Y + _dragRect.Height / 2));
            Unpin(item);
        }
        else
        {
            CommitPinnedOrder();
        }
        var (u, v) = ToDock(pos);
        if (!InZone(u, v)) SetHovered(false);
        UpdateFrame();
        EnsureAnimating();
    }

    List<DockItem> ListOf(DockItem item) => _folders.Contains(item) ? _folders : _pinned;

    /// <summary>Moves <paramref name="item"/> to the slot under <paramref name="u"/> within its own section. The Start button stays first.</summary>
    void MovePinnedTo(DockItem item, double u)
    {
        var list = ListOf(item);
        int from = list.IndexOf(item);
        if (from < 0) return;
        int first = list == _pinned ? _pinned.TakeWhile(p => p.IsStart).Count() : 0;
        int last = list.Count - 1;
        int i = _layout.ItemAt(u);
        int to;
        if (i >= 0 && list.IndexOf(_entries[i]) is >= 0 and var index) to = index;
        else if (i >= 0) to = i > _entries.IndexOf(item) ? last : first; // over another section
        else to = u < (_layout.PlateStart + _layout.PlateEnd) / 2 ? first : last;
        to = Math.Clamp(to, first, last);
        if (to == from) return;
        list.RemoveAt(from);
        list.Insert(to, item);
        RebuildEntries();
    }

    /// <summary>Writes the pinned items, in their current order, to config.json.</summary>
    void CommitPinnedOrder()
    {
        var items = _pinned.Where(p => !p.IsGhost).Select(p => p.Config).ToList();
        var folders = _folders.Where(p => !p.IsGhost).Select(p => p.Config).ToList();
        // 只替换 Items/Folders 切片：保留锁内磁盘上最新的 Settings、AppOverrides 和 LaunchpadItems。
        SaveConfigDelta(c =>
        {
            c.Items = new List<DockItemConfig>(items);
            c.Folders = new List<DockItemConfig>(folders);
            return true;
        }, "pinned order");
        _config.Items = items;
        _config.Folders = folders;
    }

    /// <summary>
    /// 把单一设置或列表切片的改动经跨进程锁写回磁盘最新配置（不把内存里可能已过期的其他切片盖回去）。
    /// </summary>
    bool SaveConfigDelta(Func<DockConfig, bool> mutate, string context)
    {
        bool ok = DockConfig.TryUpdate(mutate, TimeSpan.FromSeconds(3));
        if (!ok)
        {
            Log.Error(new InvalidOperationException("config write did not complete"), $"Saving {context}");
            AnnounceSaveFailure(context);
        }
        return ok;
    }

    /// <summary>非设置页的保存失败也弹一条系统通知（30 秒节流）；设置页失败由页内提示负责。</summary>
    void AnnounceSaveFailure(string context)
    {
        if (context.StartsWith("settings", StringComparison.Ordinal)) return;
        long now = Environment.TickCount64;
        if (now - _saveFailureNoticeAt < 30000) return;
        _saveFailureNoticeAt = now;
        string title = AppInfo.Name;
        string body = Loc.T("Changes could not be saved. The config file may be locked or read-only.");
        Task.Run(() =>
        {
            try { DndNotifier.Show(title, body); }
            catch (Exception ex) { Log.Error(ex, "Showing the save failure notice"); }
        });
    }

    /// <summary>The little cloud that replaces an icon dragged off the dock.</summary>
    void Puff(Point at)
    {
        double size = _m.IconSize;
        const int puffs = 7;
        var rng = new Random();
        for (int n = 0; n < puffs; n++)
        {
            double angle = (n + rng.NextDouble() * 0.6) * 2 * Math.PI / puffs;
            double diameter = size * (0.4 + rng.NextDouble() * 0.2);
            var move = new TranslateTransform();
            var grow = new ScaleTransform(0.5, 0.5, diameter / 2, diameter / 2);
            var cloud = new Ellipse
            {
                Width = diameter,
                Height = diameter,
                IsHitTestVisible = false,
                Fill = new RadialGradientBrush(Color.FromArgb(0xE6, 0xF4, 0xF4, 0xF6), Color.FromArgb(0x00, 0xF4, 0xF4, 0xF6)),
                RenderTransform = new TransformGroup { Children = { grow, move } },
            };
            Canvas.SetLeft(cloud, at.X - diameter / 2);
            Canvas.SetTop(cloud, at.Y - diameter / 2);
            Panel.SetZIndex(cloud, 900);
            _canvas.Children.Add(cloud);

            var ease = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(380 + rng.Next(120));
            move.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(0, Math.Cos(angle) * size * 0.6, duration) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(0, Math.Sin(angle) * size * 0.6, duration) { EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.5, 1.6, duration) { EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.5, 1.6, duration) { EasingFunction = ease });
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, duration);
            fade.Completed += (_, _) => _canvas.Children.Remove(cloud);
            cloud.BeginAnimation(OpacityProperty, fade);
        }
    }

    // Dropping files, shortcuts and folders on the dock pins them.

    static readonly string[] DroppableExtensions = [".exe", ".lnk", ".appref-ms", ".bat", ".cmd", ".url"];

    const string ShellIdListFormat = "Shell IDList Array";

    // 拖动过程中每帧都会问一次"拖进来的到底是什么"。打包应用那一支要过 shell 查询（COM + 注册表），
    // 按拖拽数据对象缓存结果，别每移动一像素就重算一遍。
    IDataObject? _dragSource;
    List<string> _dragPaths = [];

    /// <summary>拖进来的条目（带一次拖拽内的缓存）。</summary>
    List<string> DroppedPaths(IDataObject data)
    {
        if (ReferenceEquals(data, _dragSource)) return _dragPaths;
        _dragSource = data;
        _dragPaths = ScanDroppedPaths(data);
        return _dragPaths;
    }

    /// <summary>
    /// 文件 / 文件夹 / 快捷方式按路径；打包应用（从开始菜单拖 ChatGPT 这种）Shell 给的是一串裸 AUMID
    /// （<c>OpenAI.Codex_xxx!App</c>），要换成 <c>shell:AppsFolder\…</c> 才存得进去、启动得了。
    /// </summary>
    static List<string> ScanDroppedPaths(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            return files.Where(f => Directory.Exists(f)
                                    || DroppableExtensions.Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                        .Select(ShellItems.NormalizeAppTarget)
                        .Where(ShellItems.IsAppTarget)
                        .ToList();
        // This PC、控制面板、开始菜单里的打包应用：没有文件路径，只有一份 ID list。
        if (data.GetDataPresent(ShellIdListFormat) && data.GetData(ShellIdListFormat) is MemoryStream stream)
            return ShellItems.FromIdListArray(stream.ToArray())
                             .Select(ShellItems.NormalizeAppTarget)
                             .Where(p => ShellItems.IsVirtual(p) || ShellItems.IsAppTarget(p))
                             .ToList();
        return [];
    }

    bool IsPinnedTarget(string path)
    {
        var identity = AppIdentity.FromTarget(path);
        return _pinned.Concat(_folders).Any(p => !p.IsGhost
            && (string.Equals(p.Target, path, StringComparison.OrdinalIgnoreCase) || (identity.Key is not null && p.Identity.Matches(identity))));
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        HandleDragOver(e);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        HandleDragOver(e);
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        SetTrashDropHover(false);
        DropGhostAway();
    }

    static List<string> AllDroppedPaths(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files ? [.. files] : [];

    /// <summary>Whether the pointer of a drag is over the Recycle Bin.</summary>
    bool OverTrash(DragEventArgs e)
    {
        var (u, v) = ToDock(e.GetPosition(_canvas));
        if (!InZone(u, v)) return false;
        int i = _layout.ItemAt(u);
        return i >= 0 && _entries[i].IsTrash;
    }

    void SetTrashDropHover(bool hover)
    {
        if (_trashDropHover == hover) return;
        _trashDropHover = hover;
        if (_views.TryGetValue(_trash, out var view)) view.SetPressed(hover);
    }

    void HandleDragOver(DragEventArgs e)
    {
        e.Handled = true;
        if (AllDroppedPaths(e.Data).Count > 0 && OverTrash(e))
        {
            // Files dropped on the Recycle Bin are deleted (recoverably).
            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move : DragDropEffects.Link;
            SetTrashDropHover(true);
            DropGhostAway();
            return;
        }
        SetTrashDropHover(false);

        if (IsUrlDrag(e)) { e.Effects = DragDropEffects.Link; return; }

        var paths = DroppedPaths(e.Data);
        if (paths.Count == 0 || IsPinnedTarget(paths[0]))
        {
            e.Effects = DragDropEffects.None;
            DropGhostAway();
            return;
        }
        e.Effects = DragDropEffects.Link;
        if (_dropGhost is null)
        {
            _dropGhost = NewPinned(paths[0], ghost: true);
            (Directory.Exists(paths[0]) ? _folders : _pinned).Add(_dropGhost);
            RebuildEntries();
        }
        MovePinnedTo(_dropGhost, ToDock(e.GetPosition(_canvas)).U);
        UpdateFrame();
        EnsureAnimating();
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        e.Handled = true;
        if (_trashDropHover)
        {
            SetTrashDropHover(false);
            RecycleBin.Recycle(AllDroppedPaths(e.Data), _hwnd);
            CheckTrash();
            e.Effects = DragDropEffects.Link; // done: the source has nothing left to clean up
            return;
        }

        // 把浏览器地址栏 / 页面里的链接拖到 Dock：直接变成一个网页应用
        if (TryDropUrl(e)) return;

        var paths = DroppedPaths(e.Data).Where(p => !IsPinnedTarget(p)).ToList();
        var ghost = _dropGhost;
        _dropGhost = null;
        if (paths.Count == 0)
        {
            if (ghost is not null) ghost.TargetPresence = 0;
            EnsureAnimating();
            return;
        }

        if (ghost is not null)
        {
            ghost.IsGhost = false;
        }
        else
        {
            ghost = NewPinned(paths[0], ghost: false);
            (Directory.Exists(paths[0]) ? _folders : _pinned).Add(ghost);
        }
        var list = ListOf(ghost);
        int at = list.IndexOf(ghost);
        foreach (var path in paths.Skip(1))
        {
            var other = NewPinned(path, ghost: false);
            if (Directory.Exists(path) == (list == _folders)) list.Insert(++at, other);
            else (Directory.Exists(path) ? _folders : _pinned).Add(other);
        }
        CommitPinnedOrder();
        RebuildEntries();
        SyncWindows();
        e.Effects = DragDropEffects.Link;
    }

    static bool IsUrlDrag(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.Text) && !e.Data.GetDataPresent(DataFormats.UnicodeText)) return false;
        string? text = e.Data.GetData(DataFormats.UnicodeText) as string ?? e.Data.GetData(DataFormats.Text) as string;
        return !string.IsNullOrWhiteSpace(text)
            && (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    bool TryDropUrl(DragEventArgs e)
    {
        if (!IsUrlDrag(e)) return false;
        string? text = e.Data.GetData(DataFormats.UnicodeText) as string ?? e.Data.GetData(DataFormats.Text) as string;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string url = text.Trim().Split('\n')[0].Trim();
        string name = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
        _ = AddWebAppFromDropAsync(name, url);
        e.Effects = DragDropEffects.Link;
        return true;
    }

    static async Task AddWebAppFromDropAsync(string name, string url)
    {
        try
        {
            if (!WebApps.TryNormalizeUrl(url, out string normalized) || LaunchpadPins.WebAppExists(normalized)) return;
            string icon = await Task.Run(() => WebApps.EnsureIcon(name, normalized));
            int added = LaunchpadPins.AddWebApp(name, normalized, icon, out bool duplicated);
            Log.Info($"WebApp drop -> launchpad: {normalized} added={added} duplicate={duplicated}");
        }
        catch (Exception ex) { Log.Error(ex, $"Adding dropped URL {url}"); }
    }

    void DropGhostAway()
    {
        if (_dropGhost is null) return;
        _dropGhost.TargetPresence = 0;
        _dropGhost = null;
        EnsureAnimating();
    }

    /// <summary>A pinned item for a dropped file; it grows in like an app that just opened.</summary>
    static DockItem NewPinned(string path, bool ghost) =>
        new(new DockItemConfig { Target = path }) { IsGhost = ghost, Presence = 0, TargetPresence = 1 };

    /// <summary>
    /// Not running: launch. Running in the background: bring its last used window forward.
    /// Already in front: minimize it, or with several windows cycle to the next one.
    /// </summary>
    void OnItemClicked(DockItem item)
    {
        if (item.IsStart)
        {
            // 左键 = 启动台（macOS 的 Launchpad）；Shift+左键仍回 Windows 开始菜单，
            // 有些场景（固定到开始屏幕、设置入口）还是系统菜单更顺手。
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                LaunchpadWindow.Open();
                return;
            }
            // Start may already have closed itself on the press; toggling then would reopen it.
            if (!_startOpenAtPress || StartMenu.IsOpen(GetForegroundWindow())) StartMenu.Toggle();
            return;
        }
        if (item.IsTrash)
        {
            Launcher.Launch(item, _hwnd);
            return;
        }
        if (item.IsFolder)
        {
            ToggleStack(item);
            return;
        }
        if (!item.IsRunning || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            Launch(item);
            return;
        }

        var windows = item.Windows; // most recently used first
        if (windows.Count == 0)
        {
            // 进程在、但没有可交互窗口（缩到托盘 / 正在退出）：当作没在跑，重新启动一次。
            Log.Info($"{item.Name}: running without a window, launching again");
            Launch(item);
            return;
        }
        Log.Info($"Click: {item.Name} running={item.IsRunning} windows={windows.Count} inFront={windows.Any(w => w.Handle == _foregroundAtPress)}");
        bool inFront = windows.Any(w => w.Handle == _foregroundAtPress);
        if (!inFront) ActivateWindow(windows[0].Handle);
        else if (windows.Count == 1) MinimizeWindow(windows[0].Handle);
        else ActivateWindow(windows[^1].Handle);
    }

    // genie 动画删掉之后，最小化/激活回到最直接的两条路。
    void MinimizeWindow(IntPtr hwnd) => WindowActions.Minimize(hwnd);
    void ActivateWindow(IntPtr hwnd) => WindowActions.Activate(hwnd);
    void Launch(DockItem item)
    {
        if (item.IsWebApp)
        {
            try { WebApps.Open(item.WebUrl!); }
            catch (Exception ex) { Log.Error(ex, $"Opening web app {item.WebUrl}"); }
            Log.Info($"Launch: {item.Name} -> started (web app {item.WebUrl})");
            return;
        }
        // "默认以管理员启动"：开了就一律走提权路径（UAC 确认框由系统弹）
        // 点开时就跳一下（macOS 的启动弹跳）。genie 动画删掉之后，这里是唯一的"点开反馈"。
        bool bounce = !item.IsStart && !item.IsTrash && !item.IsFolder;
        if (bounce)
        {
            ClearLaunchTracking();
            _launchStartedAt = Environment.TickCount64;
            _launchForegroundAtClick = GetForegroundWindow();
            StartBounce(item, BounceKind.Launch);
        }
        LaunchResult result;
        if (item.RunAsAdmin && Launcher.CanRunAsAdmin(item))
        {
            SetForegroundWindow(_hwnd);
            result = Launcher.LaunchAsAdmin(item, _hwnd);
        }
        else result = Launcher.Launch(item, _hwnd);
        Log.Info($"Launch: {item.Name} -> {(result.Started ? "started" : result.Surfaced ? "surfaced" : "failed")}"
                 + (result.ProcessId != 0 ? $" pid={result.ProcessId}" : "")
                 + (result.Job is not null ? " job=yes" : ""));
        if (!bounce) { result.Job?.Dispose(); return; }
        if (result.Surfaced) { result.Job?.Dispose(); StopLaunchBounces("surfaced existing window"); return; }
        if (!result.Started) { result.Job?.Dispose(); StopLaunchBounces("launch failed/cancelled"); return; }
        _launchJob = result.Job;
        if (result.ProcessId != 0) _launchRoots = [unchecked((uint)result.ProcessId)];
        _launchExeName = LaunchExeName(item);
        CheckLaunchWindowShown();
    }

    /// <summary>
    /// 给这个 Dock 项指定自定义图标。选完立即生效并写进配置，
    /// 不用重启 —— Icons 的缓存清掉后 ReloadPinned 会重新构建图标。
    /// </summary>
    /// <summary>改单个图标的处理方式，立刻重载。</summary>
    void SetIconStyle(DockItem item, string? style)
    {
        // 图标样式统一写 AppOverrides：启动台和 Dock 都读这一份，谁最后改就以谁为准
        item.Config.IconStyle = null;
        Icons.Forget(item.Target);
        AppOverrides.SetStyle(item.Target, style);
        ReloadPinned();
        Log.Info($"IconStyle: {item.Name} -> {style ?? "default"}");
    }
    void PickIcon(DockItem item)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择图标",
            Filter = "图标文件|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.exe;*.dll|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;

        item.Config.IconPath = null;
        Icons.Forget(item.Target);
        AppOverrides.SetPath(item.Target, dlg.FileName);
        ReloadPinned();
        Log.Info($"Icon: {item.Name} -> {dlg.FileName}");
    }
    DockMenu BuildItemMenu(DockItem item)
    {
        var menu = new DockMenu();
        if (item.IsTrash)
        {
            menu.Add(Loc.T("Open"), () => Launcher.Launch(item, _hwnd));
            menu.Add(Loc.T("Empty Recycle Bin"), () =>
            {
                RecycleBin.Empty(_hwnd);
                CheckTrash();
            }, enabled: !_trashEmpty);
            return menu;
        }
        if (item.IsFolder)
        {
            menu.Add(Loc.T("Open"), () => Launcher.Launch(item, _hwnd));
            menu.Add(Loc.T("Show in File Explorer"), () => Reveal(Environment.ExpandEnvironmentVariables(item.Target)));
            menu.AddSeparator();
            menu.Add(Loc.T("Remove from Dock"), () => Unpin(item));
            return menu;
        }
        if (!item.IsStart)
        {
            var options = menu.AddSubmenu(Loc.T("Options"));
            bool canPin = item.Pinned || !string.IsNullOrEmpty(item.Target);
            options.Add(Loc.T("Keep in Dock"), () => Unpin(item), isChecked: item.Pinned, enabled: canPin);
            // 打游戏勿扰：窗口化的游戏没有几何特征，Game Bar 认过的那批已经自动生效（Core/GameLibrary.cs），
            // 剩下没被它收录的（私服、绿色版、小游戏启动器）在运行中的图标上手动标一次即可。
            string? gameExe = GameExeOf(item);
            if (gameExe is not null)
            {
                bool byGameBar = GameLibrary.IsGameBar(gameExe);
                bool manual = _config.Settings.GameApps.Any(g => string.Equals(g, gameExe, StringComparison.OrdinalIgnoreCase));
                if (byGameBar)
                {
                    options.Add(Loc.T("Game Mode: recognised as a game"), () => { }, isChecked: true, enabled: false);
                }
                else
                {
                    options.Add(Loc.T("Game Mode: treat this app as a game"), () =>
                    {
                        if (manual) _config.Settings.GameApps.RemoveAll(g => string.Equals(g, gameExe, StringComparison.OrdinalIgnoreCase));
                        else _config.Settings.GameApps.Add(gameExe);
                        var gameApps = new List<string>(_config.Settings.GameApps);
                        SaveConfigDelta(c => { c.Settings.GameApps = new List<string>(gameApps); return true; }, "game apps");
                        GameLibrary.Invalidate();
                        Log.Info($"DND: manual game list {(manual ? "removed" : "added")} {gameExe}");
                        RefreshForegroundGame(immediate: true);   // 用户刚点了"当作游戏"：立刻生效
                    }, isChecked: manual);
                }
            }
            if (item.Pinned)
            {
                // 应用级设置统一写 AppOverrides（和启动台同一份、最后修改生效），
                // 不再清掉整条 override 去改固定项旧字段——那会把启动台设过的图标样式/其它开关一起删掉。
                bool atStart = item.OpenAtStart;
                bool admin = item.RunAsAdmin;
                options.Add(Loc.T("Run as Administrator"), () =>
                {
                    bool next = !admin;
                    item.Config.RunAsAdmin = next;
                    AppOverrides.SetRunAsAdmin(item.Target, next);
                    ReloadPinned();
                    Log.Info($"Run as Administrator: {item.Name} = {next}");
                }, admin, true);
                options.Add(Loc.T("Open at Login"), () =>
                {
                    bool next = !atStart;
                    item.Config.OpenAtStart = next;
                    AppOverrides.SetOpenAtStart(item.Target, next);
                    ReloadPinned();
                    Log.Info($"Open at Login: {item.Name} = {next}");
                }, isChecked: atStart);
            }
            options.Add("选择图标…", () => PickIcon(item));
            if (!string.IsNullOrWhiteSpace(_config.AppOverrideFor(item.Target)?.IconPath))
                options.Add("恢复默认图标", () =>
                {
                    AppOverrides.SetPath(item.Target, null);
                    Icons.Forget(item.Target);
                    ReloadPinned();
                });

            // 图标样式逐项指定：默认规则是白底；个别图标可以单独改成白底/深色底/吸色/保持原样。
            var styleMenu = options.AddSubmenu("图标样式");
            // AppOverrides 是唯一真相源（Dock 和启动台都写这里、都按最后一次修改显示）
            string? current = _config.AppOverrideFor(item.Target)?.IconStyle?.Trim().ToLowerInvariant();
            styleMenu.Add("跟随默认", () => SetIconStyle(item, null),
                isChecked: string.IsNullOrEmpty(current) || current == "auto");
            styleMenu.Add("白色底板", () => SetIconStyle(item, "white"), isChecked: current == "white");
            styleMenu.Add("深色底板", () => SetIconStyle(item, "dark"), isChecked: current is "dark" or "black");
            styleMenu.Add("吸色填满", () => SetIconStyle(item, "fill"), isChecked: current == "fill");
            styleMenu.Add("保持原样", () => SetIconStyle(item, "raw"), isChecked: current == "raw");
            var revealPath = RevealPathOf(item);
            options.Add(Loc.T("Show in File Explorer"), () => Reveal(revealPath!), enabled: revealPath is not null);
            menu.AddSeparator();
        }

        var recent = item.IsStart ? [] : JumpList.Recent(item.Identity.Aumid);
        if (recent.Count > 0)
        {
            menu.AddHeader(Loc.T("Recent"));
            foreach (var doc in recent)
            {
                var path = doc.Path;
                menu.Add(doc.Name.Length > 50 ? doc.Name[..47] + "…" : doc.Name, () => JumpList.Open(path));
            }
            menu.AddSeparator();
        }

        if (item.Windows.Count > 0)
        {
            foreach (var window in item.Windows)
            {
                window.Title = GetWindowTitle(window.Handle); // titles are not followed live
                var title = window.Title.Length > 60 ? window.Title[..57] + "…" : window.Title;
                var handle = window.Handle;
                menu.Add(title.Length > 0 ? title : item.Name, () => ActivateWindow(handle),
                    isChecked: handle == _foregroundAtPress);
            }
            menu.AddSeparator();
        }

        if (!string.IsNullOrEmpty(item.Target))
            menu.Add(item.IsRunning ? Loc.T("New Window") : Loc.T("Open"), () => Launch(item));
        if (Launcher.CanRunAsAdmin(item))
            menu.Add(item.IsRunning ? Loc.T("New Window as Administrator") : Loc.T("Open as Administrator"), () =>
            {
                // WPF runs a menu command after the menu has closed, when the focus has gone back to the
                // app in front: take it again (the click was ours) or UAC hides its prompt in the taskbar.
                SetForegroundWindow(_hwnd);
                Launcher.LaunchAsAdmin(item, _hwnd);
            });
        if (item.IsRunning)
        {
            var handles = item.Windows.Select(w => w.Handle).ToList();
            menu.Add(Loc.T("Show All Windows"), () =>
            {
                // Least recently used first, so the last used ends on top.
                for (int i = handles.Count - 1; i >= 0; i--) WindowActions.Activate(handles[i]);
            });
            menu.Add(Loc.T("Hide"), () => handles.ForEach(WindowActions.Minimize));
            menu.AddSeparator();
            menu.Add(Loc.T("Quit"), () => handles.ForEach(WindowActions.Close));
        }
        return menu;
    }

    /// <summary>The file "Show in Explorer" selects: the shortcut or program of the item, if it is a file.</summary>
    static string? RevealPathOf(DockItem item)
    {
        var target = Environment.ExpandEnvironmentVariables(item.Target);
        if (File.Exists(target) || Directory.Exists(target)) return target;
        var exe = item.Identity.ExePath;
        return exe is not null && File.Exists(exe) ? exe : null;
    }

    static void Reveal(string path)
    {
        try
        {
            var arg = Directory.Exists(path) ? $"\"{path}\"" : $"/select,\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arg) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Show in Explorer for {path}");
        }
    }

    // ───────────────────────── Stacks, trash, Win+number ─────────────────────────

    void ToggleStack(DockItem item)
    {
        bool wasOpen = _stack?.Item == item;
        // A click outside closes the stack on the press; that same click on its icon must not reopen it.
        bool justClosed = _stackClosedItem == item && Environment.TickCount64 - _stackClosedAt < 400;
        _stack?.Close();
        if (wasOpen || justClosed) return;

        int index = _entries.IndexOf(item);
        if (index < 0) return;
        var r = ToWindow(_layout.Starts[index], _iconBase, _layout.Sizes[index], _layout.Sizes[index]);
        var anchor = ToScreenRect(r);
        var stack = new StackWindow(item, anchor, _scale, byOutsideClick =>
        {
            if (byOutsideClick)
            {
                _stackClosedItem = item;
                _stackClosedAt = Environment.TickCount64;
            }
            if (_stack?.Item == item) _stack = null;
        });
        _stack = stack;
        stack.Show();
    }

    /// <summary>
    /// The file system says when the bin's folders change. Asking the bin itself looks at every drive
    /// (several ms, and it keeps sleeping disks awake), so that is only done on those changes, when the
    /// pointer comes to the dock, and once a minute as a safety net (removable drives, new drives).
    /// </summary>
    void StartTrashWatch()
    {
        _trashWatch = RecycleBin.WatchChanges(() => Dispatcher.BeginInvoke(() =>
        {
            // A delete or an emptying is a burst of changes: look once it is over.
            if (TrashDiagnostics && !_trashDebounce.IsEnabled) Log.Info("Recycle Bin: change on disk");
            _trashDebounce.Stop();
            _trashDebounce.Start();
        }));
        if (_trashWatch.Drives == 0) Log.Info("Recycle Bin: folders cannot be watched, polling instead");
        _trashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_trashWatch.Drives > 0 ? 60 : 5) };
        _trashTimer.Tick += (_, _) => CheckTrash();
        _trashTimer.Start();
        CheckTrash();
    }

    /// <summary>Full or empty bin icon, following what is in it. The bin is read on a worker thread.</summary>
    void CheckTrash()
    {
        if (_trashChecking)
        {
            _trashRecheck = true;
            return;
        }
        _trashChecking = true;
        _trashCheckedAt = Environment.TickCount64;
        Task.Run(() => RecycleBin.IsEmpty).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _trashChecking = false;
            if (t.IsCompletedSuccessfully && t.Result != _trashEmpty)
            {
                _trashEmpty = t.Result;
                _trash.Icon = ShellItems.Icon(RecycleBin.ShellPath) ?? _trash.Icon;
                if (_views.TryGetValue(_trash, out var view)) view.Refresh();
                if (TrashDiagnostics) Log.Info($"Recycle Bin: {(_trashEmpty ? "empty" : "full")}");
            }
            if (_trashRecheck)
            {
                _trashRecheck = false;
                CheckTrash();
            }
        }));
    }

    static bool TrashDiagnostics => WindowTracker.Diagnostics;


    SettingsWindow? _settingsWindow;
    readonly object _settingsSaveLock = new();
    DockSettings? _settingsSavePending;
    int _settingsSaveWorker;
    long _saveFailureNoticeAt;

    void ShowSettings()
    {
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        var window = new SettingsWindow(_config.Settings, ApplySettings, AutoStart.IsEnabled, SetStartWithWindows, ReopenSettings,
            () => AddToLaunchpadDialog.Ask(_settingsWindow), () => Application.Current.Shutdown());
        _settingsWindow = window;
        window.Closed += (s, _) =>
        {
            if (!ReferenceEquals(_settingsWindow, s)) return;
            _settingsWindow = null;
            // 设置窗口现在算一个普通应用窗口：关掉后立刻重新判定桌面/自动隐藏，不等 400ms 轮询。
            _anyWindowAt = 0;
            _tracker?.RefreshNow();
            SyncWindows();
            EnsureAnimating();
        };
        window.Show();
        window.Activate();
        _anyWindowAt = 0;
        _tracker?.RefreshNow();
        SyncWindows();
        EnsureAnimating();
    }

    void ReopenSettings()
    {
        var old = _settingsWindow;
        _settingsWindow = null;
        old?.Close();
        ShowSettings();
    }

    void SetStartWithWindows(bool on)
    {
        _config.Settings.StartWithWindows = on;
        SaveConfigDelta(c => { c.Settings.StartWithWindows = on; return true; }, "start with windows");
        AutoStart.SetAsync(on);
    }

    /// <summary>Starts/stops the generic SMTC music island when its setting changes.</summary>
    void ReconcileMusicIsland()
    {
        bool wanted = _config.Settings.MusicIsland;
        if (wanted && _smtc is null)
        {
            _smtc = new SmtcMediaService(Dispatcher);
            _smtc.Changed += OnMediaChanged;
            _ = _smtc.StartAsync();
            Log.Info("MusicIsland: enabled (generic Windows SMTC)");
        }
        else if (!wanted && _smtc is not null)
        {
            StopMusicIsland();
            Log.Info("MusicIsland: disabled");
        }
        SyncMusicIsland();
    }

    void StopMusicIsland()
    {
        if (_smtc is not null)
        {
            _smtc.Changed -= OnMediaChanged;
            _smtc.Dispose();
            _smtc = null;
        }
        if (_musicIsland is not null)
        {
            try { _musicIsland.Close(); }
            catch (Exception ex) { Log.Error(ex, "Closing the music island"); }
            _musicIsland = null;
        }
    }

    void OnMediaChanged() => SyncMusicIsland();

    /// <summary>System task switcher (classic Alt+Tab) is a shell surface the island must not cover. Task View/Start/Search are already in _systemUiOpen.</summary>
    bool TaskSwitcherOnScreen()
    {
        foreach (var cls in new[] { "TaskSwitcherWnd", "TaskListThumbnailWnd" })
        {
            var h = FindWindow(cls, null);
            if (h != IntPtr.Zero && IsWindowVisible(h)) return true;
        }
        return false;
    }

    /// <summary>Visible native taskbar currently sitting at the top edge would cover the top-centred island.</summary>
    bool NativeTaskbarOnTop()
    {
        var tray = TaskbarState.FindExplorerTray();
        if (tray == IntPtr.Zero || !IsWindowVisible(tray)) return false;
        if (!GetWindowRect(tray, out var rect)) return false;
        return rect.Top <= CurrentDisplay().Bounds.Top + 4;
    }

    static bool RectsIntersect(in RECT a, in RECT b) =>
        a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    /// <summary>
    /// Stable screen rect representing where the island competes for space: compact home location plus
    /// whatever is currently drawn (expanded card / sliding pill). Works before the island window exists.
    /// Retracting must not make an overlapping popup look gone.
    /// </summary>
    RECT IslandConflictRectPx()
    {
        var display = CurrentDisplay();
        var home = IslandHomeRect(display);
        var island = _musicIsland;
        if (island is null) return home;
        var conflict = island.ScreenConflictRectPx();
        if (conflict.Width <= 0 || conflict.Height <= 0) return home;
        return new RECT(
            Math.Min(home.Left, conflict.Left), Math.Min(home.Top, conflict.Top),
            Math.Max(home.Right, conflict.Right), Math.Max(home.Bottom, conflict.Bottom));
    }

    /// <summary>True only when a concrete visible shell menu/floating window intersects the island conflict rect.</summary>
    bool IslandRectOverlapsWindow(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindowVisible(h) || IsCloaked(h)) return false;
        var rect = IslandConflictRectPx();
        if (rect.Width <= 0 || rect.Height <= 0) return false;
        if (!GetWindowRect(h, out var r)) return false;
        return RectsIntersect(r, rect);
    }

    /// <summary>
    /// A system popup only hides the island if it really collides with the pill. Expanding the tray overflow,
    /// quick settings or a bottom taskbar menu must NOT make the top-centred island vanish.
    /// </summary>
    bool CursorNearIslandPill(double marginDiu = 18)
    {
        if (!GetCursorPos(out var pt)) return false;
        var r = _musicIsland?.ScreenConflictRectPx() ?? IslandConflictRectPx();
        if (r.Width <= 0 || r.Height <= 0) return false;
        int m = (int)Math.Round(marginDiu * (_scale > 0 ? _scale : 1));
        return pt.X >= r.Left - m && pt.X <= r.Right + m && pt.Y >= r.Top - m && pt.Y <= r.Bottom + m;
    }

    /// <summary>
    /// Another application's floating topmost overlay (recording toolbar / tray popup etc.) occupies the
    /// island's top-centre slot. Unlike normal app windows (even accidentally topmost Chrome/ZCode, which
    /// the island still rises above), fighting these in a SetWindowPos loop makes both flicker; the island
    /// yields instead until the overlay leaves, then returns on its own.
    /// </summary>
    bool ForeignTopmostOverlayOverlapsIsland(out string source)
    {
        source = "";
        var rect = IslandConflictRectPx();
        if (rect.Width <= 0 || rect.Height <= 0) return false;
        uint self = (uint)Environment.ProcessId;
        string? found = null;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return true;
            if (!GetWindowRect(h, out var r) || !RectsIntersect(r, rect)) return true;
            long ex = (long)GetWindowLongPtr(h, GWL_EXSTYLE);
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self) return true;
            string cls = GetClassName(h);
            if (!OverlayApps.IsTopmostFloatingOverlay(ex, cls)) return true;
            found = ProcessNameOf(pid) + "/" + cls;
            return false;
        }, IntPtr.Zero);
        if (found is null) return false;
        source = "topmost-overlay:" + found;
        return true;
    }

    /// <summary>
    /// Shell overlays and foreign floating topmost overlays yield only when they actually collide with
    /// the island. The Win11 explorer desktop/tray XAML host reports a near-full-screen window, so for
    /// that host use the pointer location instead: a tray click at bottom-right is far from the
    /// top-centre pill and must not hide it.
    /// </summary>
    bool ShellOverlayOverlapsIsland(out string source)
    {
        source = "";
        if (ShellMenuForeground() && CursorNearIslandPill()) { source = "shell-host-near-pill"; return true; }
        // Do not hide for every foreground ShellExperience/Start host: their XAML bounds are unreliable and
        // they mostly live at the bottom/right. Only concrete popup windows that actually intersect yield.
        foreach (var cls in OverlayApps.HoldDockClassNames)
        {
            // Tray overflow / quick-settings panels live at the bottom-right; their XAML host can report
            // a misleadingly large or changing rect. They never own the top-centre pill, so never yield to them.
            if (cls.Contains("Overflow", StringComparison.OrdinalIgnoreCase)) continue;
            if (IslandRectOverlapsWindow(FindWindow(cls, null))) { source = cls; return true; }
        }
        if (IslandRectOverlapsWindow(FindWindow("#32768", null))) { source = "#32768"; return true; }
        if (ForeignTopmostOverlayOverlapsIsland(out var overlay)) { source = overlay; return true; }
        return false;
    }

    /// <summary>
    /// The island's own retract/show animation repaints/moves its window; the 120ms tick additionally
    /// catches overlays appearing or disappearing without a foreground change. Only re-sync on change
    /// so steady state stays cheap.
    /// </summary>
    void CheckIslandOverlayGate()
    {
        if (_smtc is null) return;
        if (IsIslandEmbedded(CurrentDisplay()))
        {
            if (!_islandOverlayOverlap) return;
            _islandOverlayOverlap = false;
            SyncMusicIsland();
            return;
        }
        bool overlap = ShellOverlayOverlapsIsland(out _);
        if (overlap == _islandOverlayOverlap) return;
        SyncMusicIsland();
    }

    /// <summary>
    /// Shared top-edge stage, vertical only: the Dock is primary chrome. As its reveal spring raises it
    /// (amount = 1 - _hide), the island collapses if expanded and yields straight DOWN to sit centred
    /// below the Dock's glass plate and magnified icons with a 9 DIU gap. Hover names are suppressed while
    /// the island is visible, so no tooltip-clearance displacement is needed. X never changes.
    /// </summary>
    void UpdateMusicIslandDockYield()
    {
        var island = _musicIsland;
        if (island is null) return;
        var display = CurrentDisplay();
        if (IsIslandEmbedded(display))
        {
            double sc = display.Scale > 0 ? display.Scale : (_scale > 0 ? _scale : 1);
            island.SetEmbeddedPlacement(true, !EdgeTop, EmbeddedIslandCenterYPx(sc));
            return;
        }
        island.SetEmbeddedPlacement(false, false, 0);
        if (IslandAtBottom)
        {
            island.SetDockYield(0, 0, false);
            return;
        }
        double amount = 0, yieldCenterY = 0;
        if (EdgeTop && (_config.Settings.AutoHide || DesktopOnly) && _hwnd != IntPtr.Zero)
        {
            amount = Math.Clamp(1 - _hide, 0, 1);
            double scale = _scale > 0 ? _scale : 1;
            // 用当前实际放大后的图标尺寸算 Dock 身体底边（而不是静态 MaxSize），收起到底时整块滑出屏幕，
            // 岛才能回到顶部常驻位；纯公式见 IslandDockYield（有单测）。
            double topDiu = IslandDockYield.YieldTopDiu(_m, _magnify, _hide, MusicIslandWindow.YieldGapDiu);
            yieldCenterY = _windowPx.Top + (topDiu + MusicIslandWindow.CompactPillHeight / 2) * scale;
        }
        // Only a desktop with no app windows has the Dock pinned open; then expansion below it is allowed.
        // The instant a window appears _lockOpen resets and pinned flips false: Dock retracts home and island resets home.
        bool pinnedDesktop = EdgeTop && _onDesktop && _lockOpen;
        island.SetDockYield(amount, yieldCenterY, pinnedDesktop);
    }

    /// <summary>任务栏在 Dock 所在屏顶部时（A1），岛贴在 Dock 内侧中央：返回胶囊中心屏幕 Y（物理像素）。</summary>
    int EmbeddedIslandCenterYPx(double scale)
    {
        if (scale <= 0) scale = 1;
        var plate = ToScreenRect(ToWindow(0, _m.EdgeGap, _length, _m.PlateThickness));
        double slidePx = _hide * (_m.EdgeGap + _m.PlateThickness + 6) * scale;
        double gapPx = MusicIslandWindow.YieldGapDiu * scale;
        double half = MusicIslandWindow.CompactPillHeight / 2 * scale;
        return EdgeTop
            ? (int)Math.Round(plate.Bottom - slidePx + gapPx + half)
            : (int)Math.Round(plate.Top + slidePx - gapPx - half);
    }

    bool IsIslandEmbedded(Display display) =>
        IslandPosition == "auto" && _taskbarLayout.Present && _taskbarLayout.Edge == TaskbarEdge.Top && _placedMonitor == display.Handle;

    RECT IslandHomeRect(Display display) =>
        MusicIslandWindow.CompactScreenRect(display, IslandAtBottom ? 0 : IslandTopOffset(display), IslandAtBottom);

    void UpdateEmbeddedIslandState()
    {
        var display = CurrentDisplay();
        bool embedded = IsIslandEmbedded(display);
        bool visible = embedded && _hide < 0.5;
        if (embedded == _islandEmbedded && (!embedded || visible == _islandEmbeddedDockVisible)) return;
        _islandEmbedded = embedded;
        _islandEmbeddedDockVisible = visible;
        if (_smtc is not null) SyncMusicIsland();
    }

    /// <summary>
    /// 岛与 Dock 共用顶边时，岛在顶部常驻位的上偏移（DIU）：顶部 Dock 常显时岛在 Dock 主体下方，
    /// 否则就是 0。覆盖判定里的岛矩形和 SyncMusicIsland 传给岛的位置必须用同一个值。
    /// </summary>
    double IslandTopOffset(Display display)
    {
        if (IslandAtBottom || !EdgeTop || _config.Settings.AutoHide || DesktopOnly) return 0;
        double scale = display.Scale > 0 ? display.Scale : _scale;
        if (scale <= 0) scale = 1;
        double bodyBottom = Math.Max(_m.EdgeGap + _m.PlateThickness, _m.EdgeGap + _m.Pad + _m.MaxSize);
        return Math.Max(0, (_windowPx.Top - display.Work.Top) / scale + bodyBottom + MusicIslandWindow.YieldGapDiu);
    }

    /// <summary>
    /// 每 120ms 查一次岛所在屏：任意最大化应用窗口，或贴着上沿压在岛常驻矩形上的贴靠窗口 → 岛随 Dock 显隐。
    /// 最大化立即生效；最后一个消失后要连续稳定两个采样点（约 120–240ms）才解除，避免窗口还原动画中闪动。
    /// </summary>
    void UpdateIslandCoverage(bool forceSync = false)
    {
        if (_hwnd == IntPtr.Zero) return;
        var display = CurrentDisplay();
        if (IsIslandEmbedded(display))
        {
            _islandCoverage.Reset();
            if (forceSync) SyncMusicIsland();
            return;
        }
        if (display.Handle != _islandCoverageDisplay)
        {
            _islandCoverageDisplay = display.Handle;
            _islandCoverage.Reset();
            forceSync = true;
        }
        var home = IslandHomeRect(display);
        bool detected = IslandScreenState.HasCoveringWindow(display, home, (uint)Environment.ProcessId, out IntPtr culprit);
        bool changed = _islandCoverage.Observe(detected, Environment.TickCount64);
        if (!changed && !forceSync) return;
        if (changed && _smtc is not null)
        {
            if (_islandCoverage.Covered)
            {
                string who = culprit != IntPtr.Zero ? $" hwnd={culprit} title='{GetWindowTitle(culprit)}'" : "";
                Log.Info($"MusicIsland: screen covered by maximized/snapped window -> follow Dock{who}");
            }
            else Log.Info("MusicIsland: screen coverage cleared -> resident");
        }
        SyncMusicIsland();
    }

    /// <summary>
    /// 指针在岛胶囊/展开卡片上（或正在拖进度条）时 Dock 保持不收起；只在顶部自动隐藏 Dock 且 Dock 已经在屏上时生效。
    /// 岛退场途中也接受（_shown 仍在）：指针追上滑走的胶囊时可以把 Dock/岛一起拉回来。
    /// 判断“在屏上”用实际可见高度而不是 `_hide < 0.99`：弹簧收尾时 _hide 0.86–0.99 这段视觉上
    /// Dock 早就只剩顶边一条了，继续接受按住会让指针一靠近岛就把 Dock 反拉出来（用户 2026-12-20：
    /// “视觉上等他收回再接近灵动岛就会再次触发”）。阈值与 UpdateHitZone 的隐藏薄条一致。
    /// </summary>
    bool IslandHoldsDockNow()
    {
        if (!CanRetract || !EdgeRevealAllowed) return false;
        double slide = _hide * (_m.EdgeGap + _m.PlateThickness + 6);
        if (_m.EdgeGap + _m.PlateThickness - slide <= 2) return false;
        var island = _musicIsland;
        if (island is null || !island.IsShown) return false;
        return island.IsPointerOverOrInteracting(12);
    }

    string IslandHoldProbeText()
    {
        bool hasCursor = GetCursorPos(out var pt);
        string cursor = hasCursor ? $"{pt.X},{pt.Y}" : "?";
        var pill = _musicIsland?.ScreenPillRectPx() ?? default;
        return $"cursor={cursor} pill={pill.Left},{pill.Top},{pill.Right},{pill.Bottom}";
    }

    /// <summary>指针压在岛上：停掉收起计时并反悔已经发出的收起请求。</summary>
    void HoldDockForIsland()
    {
        if (!_islandHoldsDock)
        {
            _islandHoldsDock = true;
            Log.Info($"MusicIsland: pointer over island - Dock held (t={Environment.TickCount64} hide={_hide:0.000}, req={_hideRequested}, {IslandHoldProbeText()})");
        }
        _hideTimer.Stop();
        _revealTimer.Stop();
        if (_hideRequested && CanRetract) SetHideRequested(false, "island-hold");
    }

    void WatchIslandHold()
    {
        bool hold = IslandHoldsDockNow();
        if (hold)
        {
            HoldDockForIsland();
        }
        else if (_islandHoldsDock)
        {
            _islandHoldsDock = false;
            Log.Info($"MusicIsland: pointer left island - Dock may hide (t={Environment.TickCount64} hide={_hide:0.000}, req={_hideRequested}, {IslandHoldProbeText()})");
            if (!_hovered && !_menuOpen && !_dragging && HideTimerOnLeave) _hideTimer.Start();
        }
    }

    /// <summary>Screenshot/recording/GameBar overlays: hide the pill so it never becomes part of the capture.</summary>
    bool CaptureOverlayForeground()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        try
        {
            // Only known capture tools / their overlay classes. Do NOT treat every ToolWindow +
            // no-redirection-bitmap window as capture: Windows 11 XAML shell flyouts (tray overflow,
            // quick settings, Start) use that exact DirectComposition style and were making the island vanish.
            if (OverlayApps.IsOverlayClass(GetClassName(fg))) return true;
            GetWindowThreadProcessId(fg, out uint pid);
            return OverlayApps.IsCaptureTool(ProcessNameOf(pid));
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Only raise when another topmost window actually overlaps the pill. A blind heartbeat SetWindowPos
    /// is what previously disturbed Dock hover; here the island is a separate tool window, and this check
    /// keeps it at the head of the topmost band without fighting normal (non-topmost) apps.
    /// 不节流：别的置顶窗口（例如 ZCode）被激活时随时可能压到岛上，每 120ms tick + 前台事件都会查一次，
    /// 只有真的被压住才 SetWindowPos。之前 700ms 节流会让窗口在最长 0.7s 内盖住灵动岛。
    /// </summary>
    /// <summary>z 序变化钩子（同一轮消息处理里回调）：仅当岛在屏时才做一次廉价覆盖检查并立即顶回。</summary>
    void OnZOrderChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnZOrderChanged), DispatcherPriority.Input);
            return;
        }
        if (_musicIsland is not { IsShown: true }) return;
        if (IsIslandEmbedded(CurrentDisplay()) && !_dockTopmost) { _islandTopGuard.Stop(); return; }
        if (!_islandGateAllowed) { _islandTopGuard.Stop(); return; }
        CheckIslandOverlayGate();
        if (!_islandGateAllowed) return;
        EnsureMusicIslandOnTop();
    }

    void EnsureMusicIslandOnTop(bool force = false)
    {
        var island = _musicIsland;
        if (island is null || !island.IsShown)
        {
            _islandTopGuard.Stop();
            return;
        }
        // 岛正在让位/隐藏（含外部置顶浮层抢位）时不要继续抢 z 序，否则每次浮层自抬都会触发
        // 一轮 SetWindowPos 来回顶，岛和浮层一起闪。
        if (!_islandGateAllowed)
        {
            _islandTopGuard.Stop();
            return;
        }
        if (IsIslandEmbedded(CurrentDisplay()))
        {
            island.SetTopmost(_dockTopmost);
            if (!_dockTopmost) { _islandTopGuard.Stop(); return; }
        }
        if (!_islandTopGuard.IsEnabled) _islandTopGuard.Start();
        // LostTopmost：被外部的 HWND_NOTOPMOST 降成普通窗口后，岛落到应用窗口后面 ——
        // 只看"上面压着的置顶窗口"永远发现不了这种情形。
        // HasOtherTopmostAbove：别的应用置顶窗口即使此刻不重叠，只要排在岛上面就先预先把岛顶回去，
        // 避免它最大化/放大的一瞬间盖住岛。
        bool lost = island.LostTopmost;
        if (force || lost || island.HasOtherTopmostAbove())
        {
            island.EnsureTopmost();
            if (!force) Log.Info(lost ? "MusicIsland: topmost restored" : "MusicIsland: raised above other topmost window");
            PlaceDockAboveIsland();
        }
    }

    /// <summary>
    /// 顶边正中是 Dock 隐藏时的呼出条（0..2 DIU）。灵动岛分层窗口整块（460×250）盖在那一段，
    /// 连胶囊上方投影像素 alpha>0 也会挡住分层窗口的鼠标穿透，鼠标推到岛上方顶边时事件被岛接走、Dock 呼不出来。
    /// 让主窗口排在岛窗口上面：隐藏时主窗口只有触发条那点像素（alpha=2），其余透明处照常透给岛（点击胶囊不受影响）；
    /// 岛本体在 y≥7 DIU、Dock 露出时岛又整体让位到板下方，两者不会互相遮挡。
    /// </summary>
    void PlaceDockAboveIsland()
    {
        if (!_islandGateAllowed || !_dockTopmost) return;
        var island = _musicIsland;
        if (island is null || !island.IsShown || _hwnd == IntPtr.Zero) return;
        IntPtr islandHwnd = new WindowInteropHelper(island).Handle;
        if (islandHwnd == IntPtr.Zero) return;
        // 目标次序：主窗口 > 岛 > 背板（岛仍在背板上面，让位到 Dock 板下方时压住背板阴影）。
        // SetWindowPos 的 hWndInsertAfter 是“排在它下面”的意思：island 插在 _hwnd 正下方。
        if (MacDock.Interop.NativeMethods.GetWindow(islandHwnd, GW_HWNDPREV) == _hwnd) return;
        bool dockAbove = false;
        for (var h = MacDock.Interop.NativeMethods.GetWindow(islandHwnd, GW_HWNDPREV); h != IntPtr.Zero; h = MacDock.Interop.NativeMethods.GetWindow(h, GW_HWNDPREV))
            if (h == _hwnd) { dockAbove = true; break; }
        // 岛被 EnsureTopmost 抬到主窗口上面时，先把主窗口提到置顶带最前（背板作为被拥有窗口跟到它下面）。
        if (!dockAbove)
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        SetWindowPos(islandHwnd, _hwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>
    /// Pushes current media, placement and whether the island is allowed to show. The island is hidden
    /// in fullscreen/launchpad/paused sessions and while an auto-hidden top Dock is revealed, so the two
    /// never overlap at the top centre. A permanently visible top Dock instead pushes the island below it.
    /// </summary>
    void SyncMusicIsland()
    {
        if (_smtc is null) return;
        // Single visibility policy. Show only when ALL hold; otherwise hide immediately:
        //  - not Launchpad, not fullscreen app, no lock/sleep/user-switch pause reason
        //  - only a shell popup that ACTUALLY intersects the pill yields it (tray overflow at the bottom does not)
        //  - classic full-screen Alt+Tab / Task View, native top taskbar, capture overlay still yield
        //  - top auto-hidden Dock only blocks once its plate physically reaches the pill (hysteresis on return);
        //    a permanently visible top Dock instead pushes the island below it
        // Music content itself decides active vs hidden in MusicIslandWindow (playing, or paused within the 2 minute linger).
        // A visible top Dock no longer hides the island: UpdateMusicIslandDockYield slides it straight
        // down below the Dock. The topDockRevealed gate therefore stays false here.
        var display = CurrentDisplay();
        bool embedded = IsIslandEmbedded(display);
        bool dockVisible = !embedded || _hide < 0.5;
        string shellOverlapSource = "";
        bool shellOverlap = embedded ? false : ShellOverlayOverlapsIsland(out shellOverlapSource);
        _islandOverlayOverlap = shellOverlap;
        bool taskSwitcher = TaskSwitcherOnScreen();
        bool atBottom = !embedded && IslandAtBottom;
        // 用户显式选了顶部/底部时，任务栏在顶部不再把岛整个关掉：顶部位置会自动落在任务栏下方。
        bool nativeTop = !embedded && IslandPosition == "auto" && NativeTaskbarOnTop();
        bool capture = CaptureOverlayForeground();
        bool allow = IslandVisibility.CanShow(
            launchpadOpen: _launchpadOpen, fullscreenApp: _fullscreen, pausedSession: _pauseReasons.Count != 0,
            shellOverlayOverlapsPill: shellOverlap, taskSwitcher: taskSwitcher, nativeTaskbarAtTop: nativeTop,
            captureOverlay: capture, topDockRevealed: false) && dockVisible;
        _islandEmbedded = embedded;
        _islandEmbeddedDockVisible = dockVisible;
        if (allow != _islandGateAllowed)
        {
            _islandGateAllowed = allow;
            if (allow) Log.Info("MusicIsland: gate open");
            else
            {
                var why = new List<string>();
                if (_launchpadOpen) why.Add("launchpad");
                if (_fullscreen) why.Add("fullscreen");
                if (_pauseReasons.Count != 0) why.Add("paused:" + string.Join("/", _pauseReasons));
                if (shellOverlap) why.Add("shell-overlay-overlap:" + shellOverlapSource);
                if (taskSwitcher) why.Add("task-switcher");
                if (nativeTop) why.Add("native-taskbar-top");
                if (capture) why.Add("capture-overlay");
                if (embedded && !dockVisible) why.Add("dock-hidden");
                Log.Info("MusicIsland: gate closed (" + string.Join(", ", why) + ")");
            }
        }
        double topOffset = atBottom ? 0 : IslandTopOffset(display);
        // 自动隐藏关闭时 Dock 常驻，但岛在最大化/贴靠覆盖时仍要收起（平时在 Dock 下方常驻）。
        bool screenCovered = embedded ? false : _islandCoverage.Covered;
        var track = _smtc.Current;
        var art = _smtc.Artwork;
        if (_musicIsland is null)
        {
            if (!allow || track is null || string.IsNullOrWhiteSpace(track.Title)) return;
            _musicIsland = new MusicIslandWindow(_smtc);
            // 鼠标进入/移动岛窗口时立即复核保持，不等 120ms 心跳。
            _musicIsland.PointerActivity = WatchIslandHold;
            Log.Info("MusicIsland: window created");
        }
        double anchorScale = display.Scale > 0 ? display.Scale : (_scale > 0 ? _scale : 1);
        int embeddedCenter = embedded ? EmbeddedIslandCenterYPx(anchorScale) : 0;
        _musicIsland.Update(track, art, allow, display, topOffset, screenCovered, embedded, embedded && !EdgeTop, embeddedCenter, atBottom);
        // If the Dock is already resting visible when media appears, attach immediately instead of waiting
        // for another Dock animation frame.
        UpdateMusicIslandDockYield();
        if (allow) EnsureMusicIslandOnTop();
        PlaceDockAboveIsland();
    }

    /// <summary>Puts the settings into effect and saves them (called by the settings window after every change). Returns false when the config could not be written.</summary>
    bool ApplySettings()
    {
        var settings = _config.Settings;
        settings.Clamp();
        // 界面先按内存里的新值生效；落盘放后台合并队列（锁内读盘 + Flush(true) 不再卡 UI 线程）。
        var snapshot = new DockSettings();
        snapshot.CopyFrom(settings);
        Theme.SetMode(settings.Theme);
        Loc.Init(settings.Language);
        _m = BuildMetrics();

        if (_chosenDisplay != settings.Display) { _displayName = _chosenDisplay = settings.Display; _currentDisplayCache = null; } // not on other changes: the dock may have followed the pointer
        UpdateFollowTimer();
        _lockOpen = false;
        _everHovered = false;
        _winDesktopHold = false;
        _desktopMaxHwnd = IntPtr.Zero;
        _maxWindowCheckAt = 0;
        _edgeForceTopmost = false;
        _desktopExitTopmost = false;
        SetHideRequested(settings.AutoHide || (DesktopOnly && MaximizedOnDockDisplay()), "settings");
        // 设置里刚改的两项（勿扰本身、自动勿扰）要立刻按新状态收掉正在呼吸的通知。
        if (NotifySuppressed) StopAttentionBounces("settings");
        // 勾选/取消勿扰状态真变了就弹一条；若上次发送失败也会在这里重试，拖滑块不动勿扰则不触发。
        if (!_gameNoticeTracker.IsInSync(NotifySuppressed)) AnnounceGameMode(manual: false);
        Place();
        UpdateFrame();
        EnsureAnimating();
        ReconcileMusicIsland();
        ApplyTheme();
        // Edge / AutoHide 可能刚改过：重算覆盖并让 SyncMusicIsland 按新的耦合方式应用。
        _islandCoverage.Reset();
        UpdateIslandCoverage(forceSync: true);
        QueueSettingsSave(snapshot);
        return true;
    }

    /// <summary>
    /// 设置写盘合并队列：只保留最新一份快照在后台写；期间的外部改动（--add-to-dock 等）仍由
    /// TryUpdate 的锁内读最新 + 改 Settings 切片保护。
    /// </summary>
    void QueueSettingsSave(DockSettings snapshot)
    {
        lock (_settingsSaveLock) _settingsSavePending = snapshot;
        if (Interlocked.Exchange(ref _settingsSaveWorker, 1) == 1) return;
        Task.Run(() =>
        {
            while (true)
            {
                DockSettings? next;
                lock (_settingsSaveLock)
                {
                    next = _settingsSavePending;
                    _settingsSavePending = null;
                }
                if (next is null)
                {
                    Interlocked.Exchange(ref _settingsSaveWorker, 0);
                    lock (_settingsSaveLock)
                    {
                        if (_settingsSavePending is null) break;
                    }
                    if (Interlocked.Exchange(ref _settingsSaveWorker, 1) == 0) continue;
                    break;
                }
                bool ok = SaveConfigDelta(c => { c.Settings.CopyFrom(next); return true; }, "settings");
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_settingsWindow is { } window) window.OnApplyResult(ok);
                }));
            }
        });
    }

    /// <summary>退出前把还没落盘的最新设置快照同步写完。</summary>
    void FlushPendingSettingsSave()
    {
        DockSettings? pending;
        lock (_settingsSaveLock)
        {
            pending = _settingsSavePending;
            _settingsSavePending = null;
        }
        if (pending is not null) SaveConfigDelta(c => { c.Settings.CopyFrom(pending); return true; }, "settings (exit)");
    }

    /// <summary>
    /// Launches, once, the apps marked "Open at Login" (only when MacDock itself was started at sign-in).
    ///
    /// 这项设置是应用级的（<see cref="DockConfig.AppOverrides"/>），所以**没固定进 Dock 的应用也照样拉起**；
    /// 固定项里的旧字段（<see cref="DockItemConfig.OpenAtStart"/>）继续生效，行为不变。
    /// </summary>
    void LaunchOpenAtStartItems()
    {
        foreach (var item in _pinned.Where(p => p.OpenAtStart && !p.IsStart && !p.IsRunning).ToList())
            Launch(item);

        // 只写在应用设置里、没固定的那些：按配置直接起一次。
        // 用 ReferenceEquals 判断"这一条是不是已经被某个固定项处理过"——两边查的是同一份列表、同一套匹配规则。
        foreach (var app in _config.AppOverrides.Where(a => a.OpenAtStart == true))
        {
            if (_config.Items.Any(i => ReferenceEquals(_config.AppOverrideFor(i.Target), app))) continue;
            var item = new DockItem(new DockItemConfig { Name = PinnedEntries.DisplayName(app.Target), Target = app.Target }, app);
            if (item.IsStart || item.IsTrash || item.IsFolder) continue;
            Log.Info($"Open at Login: starting {item.Name} (not pinned)");
            Launch(item);
        }
    }

    /// <summary>Unpins a dock item. Still running, it drops after the separator like any other open app.</summary>
    void Unpin(DockItem item)
    {
        if (_folders.Remove(item))
        {
            _config.Folders.Remove(item.Config);
            string folderTarget = item.Target;
            string folderName = item.Name;
            SaveConfigDelta(c =>
            {
                c.Folders.RemoveAll(f => !string.IsNullOrEmpty(folderTarget)
                    ? string.Equals(f.Target, folderTarget, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(f.Name, folderName, StringComparison.Ordinal));
                return true;
            }, "unpin folder");
            RebuildEntries();
            return;
        }
        if (!_pinned.Remove(item)) return;
        bool web = WebApps.UrlOf(item.Config) is not null;
        _config.Items.Remove(item.Config);
        string target = item.Target;
        string? url = item.Config.Url;
        string name = item.Name;
        SaveConfigDelta(c =>
        {
            c.Items.RemoveAll(i => !string.IsNullOrEmpty(target)
                ? string.Equals(i.Target, target, StringComparison.OrdinalIgnoreCase) && string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase)
                : string.Equals(i.Name, name, StringComparison.Ordinal));
            return true;
        }, "unpin item");
        // 网页应用从程序坞移除只去掉 Dock 固定项，启动台里的条目保留，等用户从启动台右键彻底删除。
        if (web) Log.Info($"Dock: web app unpinned from Dock ({item.Name})");
        SyncWindows();
    }

    void SetHovered(bool hovered)
    {
        if (_hovered == hovered) return;
        _hovered = hovered;
        Log.Info($"Dock hover {(hovered ? "enter" : "leave")} (t={Environment.TickCount64} hide={_hide:0.000}, req={_hideRequested}, holdNow={IslandHoldsDockNow()}, {IslandHoldProbeText()})");
        if (hovered)
        {
            _islandHoldsDock = false;
            _hideTimer.Stop();
            if (_hideRequested) _revealTimer.Start();
            // The bin icon is about to be looked at: make sure it is right (cheap, off the UI thread).
            if (Environment.TickCount64 - _trashCheckedAt > 10_000) CheckTrash();
            // A pause whose end was never reported (the pointer is here, so someone is using the PC).
            if (_pauseReasons.Count > 0)
            {
                Log.Info($"Pause never ended ({string.Join(", ", _pauseReasons)}): resuming");
                var reasons = _pauseReasons.ToList();
                foreach (var r in reasons.Skip(1)) _pauseReasons.Remove(r);
                Resume(reasons[0]);
            }
        }
        else
        {
            _revealTimer.Stop();
            _hoverIndex = -1;
            // 指针离开 Dock 可能正跨过 5.4 DIU 缝隙落向岛：当场查一次，别先起收起计时。
            if (IslandHoldsDockNow()) HoldDockForIsland();
            else if (HideTimerOnLeave) _hideTimer.Start();
        }
        EnsureAnimating();
    }

    void SetHideRequested(bool hide, string reason = "")
    {
        if (_hideRequested == hide) return;
        _hideRequested = hide;
        Log.Info($"Dock hideReq={hide} ({reason}) t={Environment.TickCount64} hide={_hide:0.000} hovered={_hovered} hold={_islandHoldsDock} {IslandHoldProbeText()}");
        if (hide && DesktopOnly)
        {
            if (DesktopExitInstant)
            {
                // 直接隐藏：不等弹簧，立即收起并降回普通层。
                _hideSpring.Snap(1);
                _hide = 1;
                _edgeForceTopmost = false;
                _desktopExitTopmost = false;
                ApplyDockTopmost(false);
                UpdateFrame();
            }
            else
            {
                // 滑动收回：动画期间临时置顶（保证在最大化窗口前也能看见滑出），收完由 CheckDesktopOnlyExit 降层。
                _desktopExitTopmost = true;
                ApplyDockTopmost(true);
            }
        }
        EnsureAnimating();
    }

    // ───────────────────────── Monitors ─────────────────────────

    /// <summary>Monitors added, removed, rescaled or a new primary: follow the change (debounced, they come in bursts).</summary>
    void ScheduleDisplayCheck()
    {
        _displayCheck.Stop();
        _displayCheck.Start();
    }

    void CheckDisplays()
    {
        var layout = Displays.Layout();
        if (layout == _displayLayout) return;
        _displayLayout = layout;
        _currentDisplayCache = null;
        Log.Info($"Displays changed: {layout}");
        _appBar?.ForgetPosition();
        Place();
        UpdateFrame();
        UpdateFollowTimer();
    }

    /// <summary>With more than one monitor, watches for the pointer pushing against the dock's edge of another one.</summary>
    void UpdateFollowTimer()
    {
        bool wanted = _config.Settings.FollowPointer && _pauseReasons.Count == 0 && Displays.All().Count > 1;
        if (wanted && !_followTimer.IsEnabled) _followTimer.Start();
        else if (!wanted) _followTimer.Stop();
        _edgeDwell = 0;
    }

    /// <summary>
    /// As on macOS: holding the pointer against the bottom (or side) edge of another monitor for a
    /// moment brings the dock there. Not while a button is down (dragging a window) or when a
    /// full-screen app is in front on that monitor.
    /// </summary>
    void FollowPointer()
    {
        if (!GetCursorPos(out var p) || _dragging || _menuOpen || _fullscreen) return;
        if (MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST) == _placedMonitor
            || (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0)
        {
            _edgeDwell = 0;
            return;
        }
        var target = Displays.FromPoint(p);
        bool atEdge = EdgeTop ? p.Y <= target.Bounds.Top : p.Y >= target.Bounds.Bottom;
        // An edge shared with another monitor is a way through, not the end of the screen.
        if (!atEdge || (EdgeTop ? target.HasNeighbourAbove(p) : target.HasNeighbourBelow(p)))
        {
            _edgeDwell = 0;
            return;
        }
        if (++_edgeDwell < 3) return; // about a third of a second against the edge
        _edgeDwell = 0;
        var foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero && GetWindowRect(foreground, out var r) && GetClassName(foreground) is not ("Progman" or "WorkerW")
            && r.Left <= target.Bounds.Left && r.Top <= target.Bounds.Top && r.Right >= target.Bounds.Right && r.Bottom >= target.Bounds.Bottom)
            return; // a full-screen game or video there
        _displayName = target.DeviceName;
        _currentDisplayCache = null;
        Place();
        SetHideRequested(false);
        if (EdgeRevealAllowed) _hideTimer.Start(); // hides again unless the pointer goes into it
        UpdateFrame();
        EnsureAnimating();
    }

    // ───────────────────────── Sleep, lock, user switch ─────────────────────────

    /// <summary>
    /// Nobody sees the dock (asleep, locked, another user in front, screen off): stop the polling.
    /// </summary>
    void Pause(string reason)
    {
        if (!_pauseReasons.Add(reason) || _pauseReasons.Count > 1) return;
        Log.Info($"Paused ({reason})");
        _tracker?.SetPaused(true);
        _trashTimer?.Stop();
        _followTimer.Stop();
        _stack?.Close();
        SetHovered(false);
        SyncMusicIsland();
    }

    void Resume(string reason)
    {
        if (!_pauseReasons.Remove(reason) || _pauseReasons.Count > 0) return;
        Log.Info($"Resumed ({reason})");
        _tracker?.SetPaused(false);
        // 只管启动台热键（F4）：全屏应用在前台时不响应；Esc 由钩子兜底关启动台
        // 按 Win：第一时间把 Dock 放出来（原生开始菜单由系统自己弹，我们不碰键）
        KeyLauncher.OnWinDown = OnWinKeyDown;
        KeyLauncher.OnShowDesktop = OnWinShowDesktop;
        KeyLauncher.OnLaunchpadTap = OnLaunchpadKey;
        // 锁屏/睡眠回来正是系统摘钩的时候：重建而不是"看着还活着就跳过"
        KeyLauncher.Reinstall(_config.Settings.LaunchpadKey, Environment.GetCommandLineArgs().Contains("--keylog"));
        _trashTimer?.Start();
        Revalidate();
        _settleTimer.Stop();
        _settleTimer.Start();
        SyncMusicIsland();
    }

    /// <summary>Anything may have changed while away: monitors, theme, Explorer, the windows, the bin, the time.</summary>
    void Revalidate()
    {
        uint pid = TaskbarState.ExplorerProcessId();
        if (pid != 0 && pid != _explorerPid)
        {
            _explorerPid = pid;
            _appBar?.Reregister();
        }
        Theme.Refresh();


        ApplyTheme();
        _tracker?.RefreshNow();
        SyncWindows();
        _displayLayout = Displays.Layout();
        _appBar?.ForgetPosition();
        Place();
        UpdateFrame();
        CheckTrash();
        UpdateFollowTimer();
    }

    void OnSessionChange(int change)
    {
        switch (change)
        {
            case WTS_SESSION_LOCK:
                Pause("lock");
                break;
            case WTS_SESSION_UNLOCK:
                Resume("lock");
                break;
            case WTS_CONSOLE_DISCONNECT:
            case WTS_REMOTE_DISCONNECT:
                Pause("user switch");
                break;
            case WTS_CONSOLE_CONNECT:
            case WTS_REMOTE_CONNECT:
                Resume("user switch");
                break;
        }
    }

    void OnPowerBroadcast(int kind, IntPtr data)
    {
        switch (kind)
        {
            case PBT_APMSUSPEND:
                Pause("sleep");
                break;
            case PBT_APMRESUMEAUTOMATIC:
            case PBT_APMRESUMESUSPEND:
                Resume("sleep");
                break;
            case PBT_POWERSETTINGCHANGE when data != IntPtr.Zero:
                // POWERBROADCAST_SETTING: the setting's GUID, the data length, then the data (0 off, 1 on, 2 dimmed).
                if (Marshal.PtrToStructure<Guid>(data) != GUID_CONSOLE_DISPLAY_STATE) break;
                int state = Marshal.ReadInt32(data, 20);
                if (state == 0) Pause("display off");
                else if (state == 1) Resume("display off");
                break;
        }
    }

    void StartDiagnostics()
    {
        LogDiagnostics();
        _diagTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _diagTimer.Tick += (_, _) => Log.Info($"RESOURCES {Diagnostics.Resources()} | events: {_tracker?.TakeEventCounts()}");
        _diagTimer.Start();
        Log.Info($"RESOURCES {Diagnostics.Resources()}");
    }

    // ───────────────────────── System events ─────────────────────────

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return MA_NOACTIVATE;
            case WM_SYSCOMMAND when ((long)wParam & 0xFFF0) == SC_MINIMIZE:
                // Win+D / 显示桌面 想最小化这条 Dock：直接拒绝，它就是外壳本身。
                handled = true;
                return IntPtr.Zero;
            case 0x0005 when (int)wParam == SIZE_MINIMIZED:   // WM_SIZE
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                handled = true;
                return IntPtr.Zero;
            case WM_SETTINGCHANGE:
                if (lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
                {
                    Theme.Refresh();
                    ApplyTheme();
                }
                break;
            case WM_DISPLAYCHANGE:
                SchedulePlace();
                ScheduleDisplayCheck();
                break;
            case WM_DPICHANGED:
                ScheduleDisplayCheck(); // the scale of a monitor changed
                break;
            case WM_WTSSESSION_CHANGE:
                OnSessionChange((int)wParam);
                break;
            case WM_POWERBROADCAST:
                OnPowerBroadcast((int)wParam, lParam);
                break;
            case WM_TIMECHANGE:
                break;
            case WM_WINDOWPOSCHANGED:
                _appBar?.NotifyWindowPosChanged();
                break;
            case WM_HOTKEY when (int)wParam == GameModeHotkeyId:
                // 游戏里摸不到 Dock，只能靠键盘进/出勿扰。
                SetGameMode(!_config.Settings.GameMode);
                handled = true;
                return IntPtr.Zero;
            case TrayIcon.CallbackMessage:
                // 托盘图标：左键直接打开设置；右键弹出菜单（含设置与打游戏勿扰）。
                switch ((int)lParam)
                {
                    case WM_LBUTTONUP:
                    case WM_LBUTTONDBLCLK:
                        ShowSettings();
                        handled = true;
                        return IntPtr.Zero;
                    case WM_RBUTTONUP:
                    case WM_CONTEXTMENU:
                        ShowTrayMenu();
                        handled = true;
                        return IntPtr.Zero;
                }
                break;
            case WM_ENDSESSION when wParam != IntPtr.Zero:
                // Signing out or shutting down: nothing after this is guaranteed to run.
                // （wParam 为 0 是"关机被取消"：会话还在，这时绝不能把自己拆掉。）
                ReleaseShell();
                break;
        }

        if (_tracker?.HandleMinimizeRect(msg, wParam, lParam) is { } minimizeReply)
        {
            handled = true;
            return minimizeReply;
        }
        if (_tracker is not null && _tracker.HandleMessage(msg, wParam, lParam))
        {
            handled = true;
        }
        else if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            // Explorer restarted and broadcasts TaskbarCreated; re-register our app bar if its PID changed.
            uint pid = TaskbarState.ExplorerProcessId();
            if (pid != 0 && pid != _explorerPid)
            {
                _explorerPid = pid;
                _appBar?.Reregister();
                SchedulePlace();
            }
            // 托盘图标挂在 Explorer 上，Explorer 重启后必须重新 NIM_ADD。
            _tray?.Readd();
        }
        else if (msg == _quitMessage && _quitMessage != 0)
        {
            // "MacDock.exe --quit" (installer, uninstaller): the same as "Quit" in the menu.
            Log.Info("Quit requested from the command line");
            Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
            handled = true;
        }

        else if (msg == _reloadMessage && _reloadMessage != 0)
        {
            // "MacDock.exe --add-to-dock <path>"：配置已经被命令行那边写好，这里重新读一遍。
            Log.Info("Reloading the dock from config (context menu)");
            Dispatcher.BeginInvoke(new Action(ReloadPinned));
            handled = true;
        }
        else if (_appBar is not null && msg == _appBar.CallbackMessage)
        {
            // Explorer 是**同步 SendMessage** 过来的：我们在这里花多久，shell 线程就卡多久
            // （所有窗口都会"无响应"）。所以只记一下、马上返回，重活丢回 Dispatcher。
            var watch = System.Diagnostics.Stopwatch.StartNew();
            switch ((int)wParam)
            {
                case ABN_POSCHANGED:
                    SchedulePlace();
                    break;
                case ABN_FULLSCREENAPP:
                    {
                        bool fullscreen = lParam != IntPtr.Zero;
                        Dispatcher.BeginInvoke(new Action(() => OnFullscreenApp(fullscreen)),
                            System.Windows.Threading.DispatcherPriority.Background);
                        break;
                    }
            }
            watch.Stop();
            if (watch.ElapsedMilliseconds > 100)
                Log.Info($"WndProc slow: 0x{msg:X} took {watch.ElapsedMilliseconds}ms (Explorer waits on this)");
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Dock 现在该不该显示：全屏应用在前就藏。这是**唯一**决定可见性的判据
    /// （启动台另由 <see cref="_launchpadOpen"/> 在调用方判断）。
    /// </summary>
    bool ShouldShowDock() => !_fullscreen;

    /// <summary>按 <see cref="ShouldShowDock"/> 同步窗口与玻璃板的可见性；<paramref name="reason"/> 只进日志。</summary>
    void ApplyVisibility(string reason)
    {
        if (_hwnd == IntPtr.Zero) return;
        bool show = ShouldShowDock();
        if (show != IsWindowVisible(_hwnd))
        {
            if (show)
            {
                ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                if (_dockTopmost)
                    SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                _backdrop.SetVisible(true);
                UpdateFrame();
                Log.Info($"{reason}: dock back");
            }
            else
            {
                ShowWindow(_hwnd, SW_HIDE);
                _backdrop.SetVisible(false);
                Log.Info($"{reason}: dock hidden");
            }
            // 只有可见性真的变了才同步岛：它挂在 120ms 心跳上，稳态下每 tick 都跑一遍扫描太浪费。
            SyncMusicIsland();
        }
    }

    /// <summary>Like the Dock, step aside while a full-screen app (video, game, presentation) is in front.</summary>
    /// <summary>把"全屏时该藏的藏、不该藏的别动"强制成不变量（判据在 <see cref="ShouldShowDock"/>）。</summary>
    void EnforceFullscreenInvariant()
    {
        if (_launchpadOpen || _hwnd == IntPtr.Zero) return;
        // 抖振保护期内不碰窗口：这段时间 _fullscreen 是冻结的，照着它强同步只会变成每 tick 一轮"藏→显→藏"。
        if (Environment.TickCount64 < _fullscreenSuspendUntil) return;
        // 按 Win 之后的窗口期一律让路：用户主动要外壳出来，不能被全屏判定推翻。
        if (ShellHoldActive()) return;
        ApplyVisibility("Fullscreen invariant");
    }

    long _switchOverlaySeenAt;
    long _switchOverlayRepairAt;
    IntPtr _fullscreenOwner;        // 已认定全屏的窗口（粘性判定用）
    uint _fullscreenPid;            // 全屏窗口所属进程（游戏换窗口时靠它找回）
    long _fullscreenLostSince;      // owner 失效的起始时间（宽限期用）

    long _otherForegroundSince;     // 另一个真实应用窗口成为前台的时间

    readonly System.Collections.Generic.List<long> _fullscreenToggles = new();   // 防抖振
    long _fullscreenSuspendUntil;

    long _anyWindowAt;
    bool _anyWindowResult;
    IntPtr _anyWindowHwnd;      // 上次判成"有应用窗口"的那个窗口（只给日志用，排查"为什么 Dock 不常驻"）
    readonly uint _ownPid = (uint)Environment.ProcessId;

    /// <summary>
    /// 屏幕上是否存在"像应用窗口"的可见顶层窗口。
    /// 判据本体在 <see cref="WindowRules.DesktopHasAppWindow"/>（与 <see cref="WindowTracker"/> 共用同一套窗口规则），
    /// 这里只剩一层 900ms 缓存：渲染帧里每帧都会问一次，靠缓存把 EnumWindows 压到最多约 1 次/秒。
    /// </summary>
    bool AnyVisibleAppWindow()
    {
        long now = Environment.TickCount64;
        if (now - _anyWindowAt < 900) return _anyWindowResult;
        _anyWindowAt = now;
        _anyWindowResult = WindowRules.DesktopHasAppWindow(_ownPid, out _anyWindowHwnd);
        return _anyWindowResult;
    }
    /// <summary>系统 UI 消失后要连续确认这么久才真正解除"按住"，避免菜单收尾时状态抖动。</summary>
    long _systemUiOffSince;

    /// <summary>
    /// 记录"系统 UI 在屏"的状态。前台一变就立刻算一次（不等 120ms 心跳），
    /// 否则会在这一拍里先按普通规则把 Dock 收一下、下一拍再弹回来 —— 用户看到的就是"闪一下"。
    /// 关闭方向加 400ms 去抖：菜单关闭瞬间窗口会闪一下，不压住会把状态抖成每秒好几次。
    /// </summary>
    void UpdateSystemUiHold(bool systemUi)
    {
        if (systemUi)
        {
            _systemUiOffSince = 0;
            if (_systemUiOpen) return;
            _systemUiOpen = true;
            // 就在这一刻把桌面锁上：不能等下一帧 OnRendering。等一帧的话，菜单关得比帧快时
            // 锁还没上、Dock 已经按普通规则收走了（用户：点「刷新」就收）。
            // 只在桌面上、Dock 基本在屏时上锁；已收起的别因为开了个菜单又弹出来，
            // 有应用窗口时托盘/菜单也不按住 Dock（从托盘启动应用要立即收起）。
            if (_hide < 0.5 && !_launchpadOpen && _onDesktop) _lockOpen = true;
            Log.Info($"Dock hold on (system menu/tray, hide={_hide:0.00}, lock={_lockOpen}, hideReq={_hideRequested})");
            SyncMusicIsland();   // the island never sits on top of system shell menus/tray panels
            EnsureAnimating();
            return;
        }

        if (!_systemUiOpen) return;
        if (_systemUiOffSince == 0) { _systemUiOffSince = Environment.TickCount64; return; }
        if (Environment.TickCount64 - _systemUiOffSince < 400) return;
        _systemUiOffSince = 0;
        _systemUiOpen = false;
        Log.Info($"Dock hold off (system menu/tray, hide={_hide:0.00}, lock={_lockOpen}, hideReq={_hideRequested})");
        // 系统 UI 一关就立刻按正常规则收；渲染循环空闲时没人算这一帧
        SyncMusicIsland();
        EnsureMusicIslandOnTop(force: true);
        EnsureAnimating();
    }

    /// <summary>有没有"按住 Dock"的窗口类在屏（托盘溢出/菜单）。用 FindWindow 逐个查，避免全量枚举。</summary>
    bool HoldWindowOnScreen()
    {
        foreach (var cls in OverlayApps.HoldDockClassNames)
        {
            var h = FindWindow(cls, null);
            if (h != IntPtr.Zero && IsWindowVisible(h)) return true;
        }
        return false;
    }

    /// <summary>explorer 的"任务切换"遮罩卡住时会吃掉所有应用的点击（见 WindowActions.RepairStuckTaskSwitcher）。</summary>
    void CheckStuckTaskSwitcher()
    {
        // 遮罩只可能是带标题的 XamlExplorerHostIslandWindow（空标题的是任务栏宿主，不能碰）。
        IntPtr overlay = IntPtr.Zero;
        for (var h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "XamlExplorerHostIslandWindow", null);
             h != IntPtr.Zero;
             h = FindWindowEx(IntPtr.Zero, h, "XamlExplorerHostIslandWindow", null))
        {
            if (IsWindowVisible(h) && GetWindowTextLength(h) > 0) { overlay = h; break; }
        }

        // Win 键开始菜单/搜索/任务视图/快速设置看前台；托盘与桌面右键菜单看窗口类。
        UpdateSystemUiHold(HoldWindowOnScreen() || ShellMenuForeground() || StartMenuOnScreen());

        long now = Environment.TickCount64;
        if (overlay == IntPtr.Zero) { _switchOverlaySeenAt = 0; _switchOverlayRepairAt = 0; return; }
        if (_switchOverlaySeenAt == 0) { _switchOverlaySeenAt = now; return; }
        if (now - _switchOverlaySeenAt < 1500) return;
        // 一次没关掉就 10 秒后再试，绝不每 120ms 往系统里灌 Esc。
        if (_switchOverlayRepairAt != 0 && now - _switchOverlayRepairAt < 10000) return;
        _switchOverlayRepairAt = now;
        if (WindowActions.RepairStuckTaskSwitcher(overlay, _switchOverlaySeenAt)) _switchOverlaySeenAt = now;
    }

    void OnFullscreenApp(bool fullscreen)
    {
        // 按 Win 之后 Explorer 仍会补发"有窗口盖住 app bar"，这条快速通道不看窗口期就会
        // 把刚放出来的 Dock 立刻收回 —— 必须先让路，窗口期过了再按真实状态判断。
        if (ShellHoldActive()) return;
        if (!fullscreen) { SetFullscreen(false); return; }

        // 快速通道：Explorer 说"有窗口盖住了 app bar"。它由别的窗口压到我们地盘触发，
        // 比"整块屏判定"早（播放器的全屏动画刚起步就能命中）。前提是它确实盖满了工作区。
        if (CoversWorkArea(GetForegroundWindow())) { SetFullscreen(true, immediate: true); return; }

        // 慢路径：不采信通知，只信我们自己的整屏判定
        if (DetectFullscreenApp()) SetFullscreen(true);
    }

    /// <summary>
    /// 这些前台窗口"盖满屏幕"也不算应用全屏 —— 全屏判定的快慢两条路共用这一份口径：
    /// 桌面/任务栏、Alt+Tab 切换器、shell 宿主、截图录屏遮罩、厂商弹窗、壁纸层。
    ///
    /// 以前两处各写一份名单，截图工具只加进了快路径（<see cref="CoversWorkArea"/>），慢路径
    /// （<see cref="DetectFullscreenApp"/>）照旧把截图遮罩判成全屏：每截一次图 Dock 收一次、
    /// 弹两条勿扰通知（各起一个 PowerShell 子进程），用户感知就是"截图慢半截"（2026-11-28 实测 3 次）。
    /// </summary>
    static bool IsNotAppFullscreen(IntPtr hwnd, string className, uint pid)
    {
        // 外壳类与进程名单都只有一份（Core/OverlayApps.cs），别在这里再抄一遍 —— 抄成两半就是
        // 2026-11-28 那个"截图工具在快路径认得、慢路径不认得"的坑。
        if (OverlayApps.IsShellHostClass(className)) return true;
        // 壁纸/桌面歌词这类"装饰层"也会铺满整屏，还会反复 True/False（网易云的 CloudMusicWallpaperView）。
        if (className.Contains("Wallpaper", StringComparison.OrdinalIgnoreCase)) return true;
        // 截图遮罩的结构性判据：工具窗样式 + 无重定向位图（见 Core/OverlayApps.IsPassiveOverlay）。
        if (OverlayApps.IsPassiveOverlay(hwnd)) return true;

        string process = ProcessNameOf(pid);
        if (OverlayApps.IsNotAppForeground(process, className)) return true;
        return OemNoise.Contains(process);
    }

    /// <summary>前台窗口是否盖满了工作区（= 已经压住我们的 appbar 那条）。用于 ABN 快速通道。</summary>
    bool CoversWorkArea(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero) return false;
        if (IsIconic(foreground)) return false;
        var className = GetClassName(foreground);

        GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == Environment.ProcessId) return false;
        if (IsNotAppFullscreen(foreground, className, pid)) return false;

        if (IsMaximized(foreground)) return false;   // 最大化窗口不是全屏
        if (!GetWindowRect(foreground, out var rect)) return false;

        var work = CurrentDisplay().Work;
        const int slack = 8;
        return rect.Left <= work.Left + slack && rect.Top <= work.Top + slack
               && rect.Right >= work.Right - slack && rect.Bottom >= work.Bottom - slack;
    }

    /// <summary>pid → 进程名（实现只有一处：<see cref="ProcessNames"/>，带 1 秒缓存）。</summary>
    static string ProcessNameOf(uint pid) => ProcessNames.Of(pid);

    /// <summary>这些进程的"全屏"窗口是厂商工具/通知弹窗，不是应用全屏。</summary>
    static readonly System.Collections.Generic.HashSet<string> OemNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "LenovoPcManager", "LenovoTray", "LenovoVantage", "LenovoVantageService", "SmartEngineHost",
        "SmartEngineHost64", "SmartEngineHostN64", "SmartEngineTray", "NahimicSvc64", "nahimicNotifSys",
        "HuionTablet", "clouddrive_desktop_widget", "Taskmgr",
    };

    DateTime _fullscreenWantedSince = DateTime.MinValue;

    // 按 Win 之后的"免收起"窗口期：这期间心跳不许把刚放出来的 Dock 再收回去。
    // 真因：开始菜单要几十毫秒才拿到前台，这中间心跳看到前台还是全屏游戏 → 立刻收起 → "闪一下".
    long _winHoldUntil;
    bool _startWasOnScreen;   // 开始菜单出现过：等它一关就立刻恢复判断，不再空等
    bool _winClosing;         // 这次按 Win 是去"关"开始菜单：菜单在场期间不再续窗口期（否则外壳赖着不走）
    long _lastWinOpenAt;      // 上次"开菜单"的按键时刻：用来把按住 Win 的自动重复排除掉

    /// <summary>
    /// 按 Win 的统一处理（钩子线程 → UI 线程）。启动与"锁屏恢复"两处安装点都指向这里，
    /// 免得再出现"其中一份漏掉窗口期"那种分叉（2026-11-01 就踩过一次）。
    /// </summary>
    void OnWinKeyDown()
    {
        long now = Environment.TickCount64;
        // 开始菜单此刻已经在屏 = 这次按 Win 是去关它。按住 Win 的自动重复也会走到这里，
        // 用"距上次开菜单超过 600ms"把重复按键排除，否则长按会把自己刚设的窗口期打断。
        if (StartMenuOnScreen() && now - _lastWinOpenAt > 600)
        {
            _winClosing = true;
            _startWasOnScreen = false;
            _winHoldUntil = now + 150;   // 关菜单不需要长窗口期：外壳跟着一起收回去，别赖在桌上
            Log.Info("Win key: closing the start menu - shell follows");
            return;
        }

        _lastWinOpenAt = now;
        _winClosing = false;
        // 1.2s 内不许收起：开始菜单要几十毫秒才拿到前台，全屏游戏还会中途把它抢回去一帧，
        // 600ms 实测不够（燕云全屏下按下 Win 后 159ms 就被收回，用户根本没看见）。
        _winHoldUntil = now + 1200;
        Log.Info($"Win key: down (fullscreen={_fullscreen}, hold=1200ms)");   // 时间轴对齐用：钩子到底收没收到一看便知
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (_fullscreen) SetFullscreen(false, immediate: true);
        EnsureShellVisible();
        sw.Stop();
        if (sw.ElapsedMilliseconds > 30) Log.Info($"Win key: shell restore took {sw.ElapsedMilliseconds}ms");
    }

    /// <summary>启动台热键（F4）：全屏应用在前台时不响应。两处安装点共用。</summary>
    void OnLaunchpadKey()
    {
        if (_fullscreen)
        {
            Log.Info("Launchpad key ignored: a fullscreen app is in front");
            return;
        }
        if (LaunchpadWindow.IsOpen) LaunchpadWindow.CloseIfOpen();
        else LaunchpadWindow.Open();
    }

    // 收起前的确认时间。早期是 1.5s（挡开机临时全屏），后来为了压误判加到 3s；
    // 但误判的真因（最大化窗口 / 铺满工作区 / 直接采信 ABN_FULLSCREENAPP）都已各自修好，
    // 3s 只会让播放器全屏时 Dock 迟迟不收起（实测用户直接感知为"消失得很慢"）。
    // 现在 0.25s：既不会误收，又基本无感。
    const double FullscreenDebounceSeconds = 0.05;


    /// <summary>现在是否处于"按了 Win，先别收起"的窗口期（开始菜单在屏幕上时顺延）。</summary>
    bool ShellHoldActive()
    {
        // 正在关开始菜单：既不续期也不回退，让那 150ms 的收尾窗口照原样走完
        if (_winClosing) return Environment.TickCount64 < _winHoldUntil;
        bool startNow = StartMenuOnScreen();
        long now = Environment.TickCount64;
        if (startNow)
        {
            _startWasOnScreen = true;
            _winHoldUntil = Math.Max(_winHoldUntil, now + 800);   // 菜单开着就一直顺延（不回退已有的窗口期）
        }
        else if (_startWasOnScreen)
        {
            // 菜单"看起来消失了"。这里**不能**把窗口期清零：全屏游戏抢回前台的那一帧
            // 也会走到这里，清 0 等于按 Win 的保护当场作废（燕云实测：外壳只活了 159ms）。
            // 改成再给 350ms 宽限，跨过"菜单渲染中/游戏抢焦点"的空档。
            _startWasOnScreen = false;
            _winHoldUntil = Math.Max(_winHoldUntil, now + 350);
        }
        return Environment.TickCount64 < _winHoldUntil;
    }

    /// <summary>
    /// 系统菜单宿主当前是否在前台：开始菜单、桌面右键菜单。
    /// 2026-11-30 实测：桌面空白处右键时前台是 <c>XamlExplorerHostIslandWindow_WASDK</c>
    /// （标题为空、窗口常驻可见），既不是 Progman 也不是 StartMenuClasses 里收窄过的三种，
    /// 只能按"前台类名 + shell 进程"认。
    /// </summary>
    bool ShellMenuForeground()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (!OverlayApps.IsShellMenuClass(GetClassName(fg))) return false;
        try
        {
            GetWindowThreadProcessId(fg, out uint pid);
            string proc = ProcessNameOf(pid);
            return proc is "explorer" or "StartMenuExperienceHost" or "ShellExperienceHost" or "SearchHost" or "ShellHost";
        }
        catch (Exception) { return false; }
    }

    bool StartMenuOnScreen()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        string cls = GetClassName(fg);
        if (!OverlayApps.IsStartMenuClass(cls)) return false;
        // Windows.UI.Core.CoreWindow 这个类太泛（设置、输入法候选、UWP 都用它），必须再按进程收窄：
        // 只认开始菜单/搜索/任务视图这几个 shell 宿主，否则游戏里打字弹出输入法也会被当成开始菜单，
        // 白白把全屏游戏的 Dock 拉出来。
        try
        {
            GetWindowThreadProcessId(fg, out uint pid);
            string proc = ProcessNameOf(pid);
            return proc is "SearchHost" or "SearchApp" or "StartMenuExperienceHost"
                           or "ShellExperienceHost" or "ShellHost" or "explorer";
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// 收起 / 放回 Dock 与玻璃板。macOS 在有全屏应用时也会自动隐藏 Dock。
    /// 由 Explorer 的 ABN_FULLSCREENAPP 或我们自己的检测（见 <see cref="DetectFullscreenApp"/>）驱动。
    /// </summary>
    void SetFullscreen(bool fullscreen, bool immediate = false)
    {
        if (fullscreen && _fullscreen != fullscreen && !immediate)
        {
            if (_fullscreenWantedSince == DateTime.MinValue) _fullscreenWantedSince = DateTime.UtcNow;
            if ((DateTime.UtcNow - _fullscreenWantedSince).TotalSeconds < FullscreenDebounceSeconds) return;
        }
        if (!fullscreen) _fullscreenWantedSince = DateTime.MinValue;
        else if (_fullscreenWantedSince == DateTime.MinValue) _fullscreenWantedSince = DateTime.UtcNow;

        if (_fullscreen == fullscreen) return;

        // 抖振保护：有的应用（壁纸/歌词/某些播放器）会每几秒 True/False 一次。
        // 每次都跟着收/放，等于让 Explorer 的 appbar 链不停地忙 —— 用户会看到"窗口偶尔没反应"。
        var nowTicks = Environment.TickCount64;
        while (_fullscreenToggles.Count > 0 && nowTicks - _fullscreenToggles[0] > 15000) _fullscreenToggles.RemoveAt(0);
        if (nowTicks < _fullscreenSuspendUntil && !immediate)
        {
            // 冻结状态：这里**不要**写 _fullscreen。写了之后自愈路径（不变量 / EnsureShellVisible）
            // 会照着被污染的状态反复搬窗口 —— 日志里每秒一次的"藏了又显示"就是这么来的。
            Log.Info($"Fullscreen: ignored ({fullscreen}) - flapping guard active");
            return;
        }
        if (immediate)
        {
            // 用户显式操作（按 Win / 回到桌面）打断抖振保护，且不计入抖振统计
            _fullscreenSuspendUntil = 0;
            _fullscreenToggles.Clear();
        }
        else
        {
            _fullscreenToggles.Add(nowTicks);
            if (_fullscreenToggles.Count > 4)
            {
                _fullscreenSuspendUntil = nowTicks + 30000;
                _fullscreenToggles.Clear();
                Log.Info("Fullscreen: toggling too often - suspending fullscreen handling for 30s");
            }
        }
        Log.Info(fullscreen
            ? $"Fullscreen: True (waited {(DateTime.UtcNow - _fullscreenWantedSince).TotalMilliseconds:0}ms{(immediate ? ", fast path" : "")}) <- {DescribeForeground()}"
            : "Fullscreen: False");
        _fullscreen = fullscreen;

        // 进游戏（前台全屏）自动勿扰：全屏期间已经挂着的通知呼吸要当场收掉。
        if (fullscreen && _config.Settings.GameModeAuto) StopAttentionBounces("fullscreen game");
        // 退出全屏后前台可能还是那个窗口化的游戏（或者回到了另一个游戏窗口），按 exe 再认一次。
        // 全屏翻转本身已经过 800ms 防抖，这里不必再等一层。
        RefreshForegroundGame(immediate: true);
        AnnounceGameMode(manual: false);

        // 可见性只有一个决定点（ShouldShowDock）：退出全屏时若原生任务栏正露着，
        // 就继续保持让位，而不是无条件把 Dock 放出来 —— 那是"Dock 和任务栏同时显示"的来源。
        ApplyVisibility("Fullscreen");
    }

    /// <summary>前台窗口是否盖住了整块屏（含我们 app bar 那条）= 无边框全屏 / 全屏游戏。</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Placement
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);

    /// <summary>在指定进程里找一个"仍然铺满屏幕"的顶层窗口（游戏换窗口/重建 hwnd 时用）。</summary>
    IntPtr FindFullscreenWindowOfPid(uint pid)
    {
        IntPtr found = IntPtr.Zero;
        var bounds = CurrentDisplay().Bounds;
        var work = CurrentDisplay().Work;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != pid) return true;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            if (IsFullscreenRect(rect, bounds))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// 是不是"另一个应用的真实窗口"（判断用户是否主动切走了全屏应用）。
    /// 通知气泡、输入法、托盘弹窗、shell 自身窗口都不算。
    /// </summary>
    bool IsOtherAppWindow(IntPtr hwnd)
    {
        var root = GetAncestor(hwnd, 2 /* GA_ROOT */);
        if (root == IntPtr.Zero || root == _fullscreenOwner) return false;
        if (!IsWindowVisible(root) || IsIconic(root)) return false;
        if (GetWindowTextLength(root) == 0) return false;

        GetWindowThreadProcessId(root, out uint pid);
        // 同一个进程的**另一个窗口**不算"用户切走了"：
        // 实测游戏（燕云十六声）全屏时会把自己的另一个顶层窗口（title='yysls.exe'）顶到前台，
        // 之前这里只比对 hwnd，于是被当成"切到别的应用"→ 1 秒后退出全屏 → Dock 弹出来。
        if (pid == _fullscreenPid) return false;
        if (pid == Environment.ProcessId) return false;
        string name = ProcessNameOf(pid);
        if (name is "explorer" or "ShellExperienceHost" or "StartMenuExperienceHost"
            or "SearchHost" or "SearchApp" or "ShellHost" or "LockApp" or "TextInputHost"
            || OemNoise.Contains(name)) return false;

        long ex = (long)GetWindowLongPtr(root, GWL_EXSTYLE);
        if ((ex & WS_EX_TOOLWINDOW) != 0) return false;
        return GetWindowRect(root, out var r) && r.Width > 200 && r.Height > 150;
    }

    /// <summary>
    /// 矩形是否盖满整块屏幕 —— 判据本体在 <see cref="FullscreenGeometry.CoversScreen"/>（纯几何，有单测）。
    /// 这里只做一次转发，别再往这个方法里塞逻辑。
    /// </summary>
    static bool IsFullscreenRect(RECT rect, RECT bounds) => FullscreenGeometry.CoversScreen(rect, bounds);

    /// <summary>窗口是否处于"最大化"状态（SW_SHOWMAXIMIZED = 3）。</summary>
    static bool IsMaximized(IntPtr hwnd)
    {
        var placement = new Placement { length = System.Runtime.InteropServices.Marshal.SizeOf<Placement>() };
        return GetWindowPlacement(hwnd, ref placement) && placement.showCmd == 3;
    }
    /// <summary>描述当前前台窗口（进程/类名/标题/尺寸），用于排查"谁让我们收起了 Dock"。</summary>
    static string DescribeForeground()
    {
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return "none";
            string className = GetClassName(foreground);
            GetWindowThreadProcessId(foreground, out uint pid);

            string process = "?";
            process = ProcessNameOf(pid);
            var titleBuffer = new System.Text.StringBuilder(256);
            _ = GetWindowText(foreground, titleBuffer, titleBuffer.Capacity);
            string title = titleBuffer.ToString();
            GetWindowRect(foreground, out var rect);
            return $"{process} class={className} rect=({rect.Left},{rect.Top}) {rect.Width}x{rect.Height} title='{title}'";
        }
        catch (Exception) { return "unavailable"; }
    }
    bool DetectFullscreenApp()
    {
        var foreground = GetForegroundWindow();

        // 关键修正：游戏/播放器的**子窗口**经常拿到前台，子窗口矩形当然不等于整块屏。
        // 先把前台归一成 root window 再做几何判断，否则会判成"不是全屏"，Dock 就在全屏画面上蹦出来。
        var rootWindow = GetAncestor(foreground, 2 /* GA_ROOT */);
        if (rootWindow != IntPtr.Zero) foreground = rootWindow;

        // 粘性：已认定全屏的窗口还在、还铺满 → 保持全屏，完全不看当前前台是谁
        // （通知/托盘气泡/微信消息抢一下前台就弹 Dock 的毛病就是这么来的）
        if (_fullscreenOwner != IntPtr.Zero)
        {
            bool stillFullscreen = IsWindow(_fullscreenOwner)
                                   && IsWindowVisible(_fullscreenOwner)
                                   && !IsIconic(_fullscreenOwner)
                                   && GetWindowRect(_fullscreenOwner, out var ownerRect)
                                   && IsFullscreenRect(ownerRect, CurrentDisplay().Bounds);

            if (!stillFullscreen && _fullscreenPid != 0)
            {
                // 游戏/UE 引擎会重建窗口：旧 hwnd 没了，但同进程还有另一个铺满的窗口 → 换过去
                var replacement = FindFullscreenWindowOfPid(_fullscreenPid);
                if (replacement != IntPtr.Zero)
                {
                    Log.Info($"Fullscreen: owner replaced by another window of pid {_fullscreenPid} (hwnd {replacement})");
                    _fullscreenOwner = replacement;
                    stillFullscreen = true;
                    _fullscreenLostSince = 0;
                }
            }

            if (!stillFullscreen && _fullscreenOwner != IntPtr.Zero)
            {
                // 宽限期：确实找不到就再等 800ms 才真的退出（避免一帧的抖动把 Dock 弹出来）
                if (_fullscreenLostSince == 0) _fullscreenLostSince = Environment.TickCount64;
                else if (Environment.TickCount64 - _fullscreenLostSince < 800) stillFullscreen = true;
            }

            if (stillFullscreen)
            {
                _fullscreenLostSince = 0;
                if (foreground != IntPtr.Zero && foreground != _fullscreenOwner && IsOtherAppWindow(foreground))
                {
                    if (_otherForegroundSince == 0)
                    {
                        // 只记一次：这个方法 120ms 跑一次，原来放在返回路径上会刷出约 8 条/秒
                        _otherForegroundSince = Environment.TickCount64;
                        GetWindowThreadProcessId(foreground, out uint fgPid);
                        Log.Info($"Fullscreen: kept (owner still fullscreen, foreground is {ProcessNameOf(fgPid)})");
                    }
                    else if (Environment.TickCount64 - _otherForegroundSince >= 1000)
                    {
                        // 前台连续 1 秒都是别的应用：用户确实切走了，整组状态一起清干净
                        DropFullscreenOwner("another app stayed in front");
                    }
                }
                else
                {
                    _otherForegroundSince = 0;
                }

                if (_fullscreenOwner != IntPtr.Zero) return true;
            }
            else
            {
                DropFullscreenOwner("owner no longer fullscreen");
            }
        }

        if (foreground == IntPtr.Zero) return false;
        if (IsIconic(foreground)) return false;
        var className = GetClassName(foreground);

        GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == Environment.ProcessId) return false;
        // 桌面/任务栏/Alt+Tab 切换器/shell 宿主/截图录屏遮罩/厂商弹窗/壁纸层：一律不是"应用全屏"。
        // 这里与 CoversWorkArea 用同一份口径，别再各写一半（截图工具漏在这一边的就是 2026-11-28 那个坑）。
        if (IsNotAppFullscreen(foreground, className, pid)) return false;

        if (!GetWindowRect(foreground, out var rect)) return false;
        var display = CurrentDisplay();
        var bounds = display.Bounds;
        // 8px 容差：有些播放器全屏会留 1~4px 边框，2px 会漏判（Dock 迟迟不收）
        // "最大化"!= "全屏"：
        // · 最大化窗口的矩形 == 工作区（让开系统或 Dock 的 app bar），不算全屏；
        // · 浏览器 F11 / GTK 全屏后 showCmd 可能仍报 SW_SHOWMAXIMIZED，但窗口压住了两条 appbar → 算全屏。
        if (IsMaximized(foreground) && !IsFullscreenRect(rect, bounds)) return false;

        // 判据一：四条边都贴住屏幕（IsFullscreenRect，8px 容差）
        bool fullscreen = IsFullscreenRect(rect, bounds);

        // 判据二原本是"覆盖 ≥95% 屏幕面积也算全屏"，现在必须去掉：
        // 最大化的窗口是 (-11,-59) 2582x1622，面积是屏幕的 102%，会直接命中这一条
        // （实测 dmghg：只最大化，Dock 却被收了起来）。贴边判据已经包含"比屏幕大几像素"的情况。
        if (fullscreen)
        {
            _fullscreenOwner = GetAncestor(foreground, 2 /* GA_ROOT */);
            GetWindowThreadProcessId(_fullscreenOwner, out _fullscreenPid);
            _fullscreenLostSince = 0;
        }
        return fullscreen;
    }

    /// <summary>
    /// 退出"粘性全屏"。owner / pid / 两个时间戳必须一起清干净：
    /// 只清 owner 会留下旧 pid，之后 FindFullscreenWindowOfPid 可能把别的全屏窗口认领成"同一个游戏"。
    /// </summary>
    void DropFullscreenOwner(string reason)
    {
        Log.Info($"Fullscreen: dropped ({reason})");
        _fullscreenOwner = IntPtr.Zero;
        _fullscreenPid = 0;
        _otherForegroundSince = 0;
        _fullscreenLostSince = 0;
    }

    /// <summary>--menu：在固定位置弹一个样例菜单（只用于截图验收外观）。</summary>
    void PreviewMenuForDiagnostics()
    {
        var menu = new DockMenu();
        menu.Add(Loc.T("Open"), () => { });
        menu.Add(Loc.T("Show in File Explorer"), () => { }, enabled: false);
        menu.AddSeparator();
        menu.Add("Pin to Dock", () => { }, isChecked: true);
        menu.Add("Options", () => { });
        menu.AddSeparator();
        menu.AddHeader("RECENT");
        menu.Add("report-final.pdf", () => { });
        menu.Add("a-very-long-document-name-that-should-ellipsize.pdf", () => { });
        menu.ShowAt(_hwnd, 900, 700);
    }

    void ApplyTheme()
    {
        bool dark = Theme.IsDark;
        // Hover bubble: near-black glass with white text in the dark, clean white with black text in the light.
        _label.Background = new SolidColorBrush(dark ? Color.FromArgb(0xE6, 0x10, 0x10, 0x14) : Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
        _label.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
        _labelText.Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F));
        if (dark != _iconsDark)
        {
            _iconsDark = dark;
            ReloadIconsForTheme();
        }
        // 描边与阴影随 BackdropWindow 一起换色：它们在同一个窗口里，颜色也只在那里定义一次。
        foreach (var view in _views.Values) view.Refresh();
        _backdrop.ApplyTheme();
        _musicIsland?.ApplyTheme();
        if (_settingsWindow is { IsVisible: true } settingsWindow && Theme.Mode == "system")
            settingsWindow.OnSystemThemeChanged();
    }

    /// <summary>图标解码尺寸变了：后台按新尺寸重载当前图标，完成后 UI 线程换掉 Image.Source。</summary>
    async void ReloadIconsForScale()
    {
        var items = _entries.ToList();
        if (items.Count == 0) return;
        try { await Task.Run(() => { foreach (var item in items) item.ReloadIcon(); }); }
        catch (Exception ex) { Log.Error(ex, "Reloading icons after a size change"); return; }
        foreach (var view in _views.Values) view.Refresh();
    }

    /// <summary>切深浅色后后台重画 Dock 图标（描边深浅两套）；完成后回到 UI 线程换掉 Image.Source。</summary>
    async void ReloadIconsForTheme()
    {
        bool dark = _iconsDark;
        var items = _entries.ToList();
        try
        {
            await Task.Run(() => { foreach (var item in items) item.ReloadIcon(); });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reloading icons after a theme change");
            return;
        }
        if (dark != _iconsDark) return;   // 期间又切回去了，让下一次那轮收尾
        foreach (var view in _views.Values) view.Refresh();
        Log.Info($"Icons: re-rendered for {(dark ? "dark" : "light")} theme ({items.Count} items)");
    }

    void LogDiagnostics()
    {
        foreach (var item in _pinned)
            Log.Info($"PINNED  {item.Name,-28} aumid={item.Identity.Aumid} exe={item.Identity.ExePath}");
        foreach (var window in _tracker!.Windows)
        {
            var owner = OwnerOf(window);
            Log.Info($"WINDOW  {window.Title,-40} aumid={window.Identity.Aumid} exe={window.Identity.ExePath} -> {owner?.Name ?? "(none)"}{(owner is { Pinned: false } ? " [not pinned]" : "")}");
        }
    }
}

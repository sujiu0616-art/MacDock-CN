using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// "盖满屏幕但不是应用在消费内容"的前台窗口：系统 shell 宿主，加上截图/录屏/游戏栏这类**遮罩**。
///
/// 这份名单只写一遍，全屏判定的两条路径（Explorer 的 ABN 快路径 <c>CoversWorkArea</c> 与自己的
/// 整屏慢路径 <c>DetectFullscreenApp</c>）共用。2026-11-28 的坑就是两份各写一半：快路径认得截图工具、
/// 慢路径不认得 —— 于是每按一次截图：Dock 收起来 → 弹两条「打游戏勿扰模式」通知（每条起一个
/// PowerShell 子进程）→ 遮罩关掉 Dock 再弹回来。用户感知就是"截图慢半截"。
/// </summary>
internal static class OverlayApps
{
    /// <summary>系统 shell 宿主：开始菜单、搜索、任务视图、锁屏、输入法候选窗。</summary>
    static readonly HashSet<string> ShellHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
        "ShellHost", "LockApp", "TextInputHost",
    };

    /// <summary>截图/录屏/游戏栏：它们的全屏覆盖窗不是"在全屏看内容"。</summary>
    static readonly HashSet<string> CaptureTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnippingTool", "ScreenSketch", "ScreenClippingHost", "SnipAndSketch", "GameBar", "GameBarFTServer",
    };

    /// <summary>
    /// 系统外壳自绘的窗口类：桌面、任务栏、开始菜单/搜索/任务视图宿主、任务切换器、输入法候选。
    /// 它们"铺满屏幕"也不是应用全屏。**真实应用不在此列** —— UWP 的 ApplicationFrameWindow
    /// 要留给调用方自己判断（全屏判定也认它是应用）。
    /// </summary>
    static readonly HashSet<string> ShellHostClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "SHELLDLL_DefView", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "MultitaskingViewFrame", "TaskSwitcherWnd", "TaskListThumbnailWnd",
        "XamlExplorerHostIslandWindow", "XamlExplorerHostIslandWindow_WASDK",
        "ForegroundStaging", "Windows.UI.Core.CoreWindow",
        "EdgeUiInputTopWndClass", "Shell_InputSwitchTopLevelWindow",
    };

    /// <summary>
    /// 开始菜单/搜索/任务视图的宿主类。比 <see cref="ShellHostClasses"/> 窄：只有这三个类可能承载
    /// 开始菜单，用宽的那份会把"游戏里弹出的输入法候选窗"也当成开始菜单，白白把全屏游戏的 Dock 拉出来。
    /// </summary>
    static readonly HashSet<string> StartMenuClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow", "MultitaskingViewFrame",
    };

    /// <summary>
    /// 遮罩窗口自己的类名。Win11 截图工具有两个顶层窗口都是遮罩：<c>XamlWindow</c> 与
    /// <c>SnipOverlayRootWindow</c>，进程名都还是 SnippingTool —— 进程判断命中就够了，这里再记一道。
    /// </summary>
    static readonly HashSet<string> OverlayClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnipOverlayRootWindow",
    };

    /// <summary>
    /// 系统外壳的弹出层：右键菜单、托盘溢出。它们有**非空标题**（Win11 的 XAML 菜单标题是
    /// "主机弹出窗口"），如果不排除，<c>AnyVisibleAppWindow</c> 会把桌面右键菜单当成
    /// "有应用窗口" → 桌面锁失效 → Dock 收起（2026-11-30 用户实测）。
    /// 其中托盘溢出与 Win11 右键菜单还属于"在屏期间按住 Dock"的例外（见 <see cref="HoldDockClasses"/>）。
    /// </summary>
    static readonly HashSet<string> ShellPopupClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "#32768",                                   // 经典 Win32 菜单（桌面/任务栏/系统菜单）
        "Xaml_WindowedPopupClass",                  // Win11 XAML 弹出（桌面右键菜单、任务栏菜单、托盘浮层）
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
    };

    /// <summary>
    /// 其余"不是应用窗口"的窗口类：工具提示、输入法候选。
    /// 它们会短暂出现在屏幕上，但**不该**被算成应用窗口（会破坏桌面锁）；也不用来按住 Dock
    /// （否则打字时输入法候选窗一直可见，Dock 就永远不收起）。
    /// </summary>
    static readonly HashSet<string> NonAppWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "tooltips_class32", "MSCTFIME UI", "IME",
    };

    /// <summary>
    /// 系统菜单宿主类：开始菜单、搜索、任务视图，**以及桌面右键菜单**
    /// （2026-11-30 实测：桌面右键时前台是 <c>XamlExplorerHostIslandWindow_WASDK</c>，不是 Xaml_WindowedPopupClass）。
    /// 常驻可见，不能按"窗口是否可见"判，只能看它是不是前台。
    /// </summary>
    static readonly HashSet<string> ShellMenuClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "XamlExplorerHostIslandWindow", "XamlExplorerHostIslandWindow_WASDK",
    };

    /// <summary>WS_EX_NOREDIRECTIONBITMAP：窗口自己用 DirectComposition 画，不经过 DWM 重定向位图。</summary>
    const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    public static bool IsShellHost(string? process) => process is not null && ShellHosts.Contains(process);

    public static bool IsCaptureTool(string? process) => process is not null && CaptureTools.Contains(process);

    public static bool IsOverlayClass(string? className) => className is not null && OverlayClasses.Contains(className);

    /// <summary>
    /// 这些系统 UI 在屏时，Dock **不许收起**（用户 2026-11-30 定的口径）：
    /// 任务栏托盘/溢出面板、Win 键开始菜单（由 <c>StartMenuOnScreen</c> 另行判断）、桌面空白处右键菜单。
    /// 注意只放"菜单/浮层"类：窗口宿主 <c>XamlExplorerHostIslandWindow</c> 是常驻可见的，不能按类名判。
    /// </summary>
    static readonly HashSet<string> HoldDockClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Xaml_WindowedPopupClass",                  // Win11 桌面/任务栏右键菜单、托盘浮层
    };

    /// <summary>系统外壳窗口类：桌面/任务栏/开始菜单宿主、系统弹出层、工具提示与输入法窗口。</summary>
    public static bool IsShellHostClass(string? className) =>
        className is not null
        && (ShellHostClasses.Contains(className) || ShellPopupClasses.Contains(className) || NonAppWindowClasses.Contains(className));

    /// <summary>这个窗口类出现时，要把 Dock 按住不让它收起（托盘溢出 / 桌面右键菜单）。</summary>
    public static bool ShouldHoldDockOpen(string? className) =>
        className is not null
        && (HoldDockClasses.Contains(className)
            // Win11 不同 build 的溢出面板类名变过（NotifyIconOverflowWindow / TopLevelWindowForOverflowXamlIsland），
            // 按子串兜住，避免下一次改名又漏。
            || className.Contains("Overflow", StringComparison.OrdinalIgnoreCase));

    /// <summary>按住 Dock 的窗口类名（给 FindWindow 用，避免每次 120ms 全量枚举窗口）。</summary>
    public static IEnumerable<string> HoldDockClassNames => HoldDockClasses;

    public static bool IsStartMenuClass(string? className) => className is not null && StartMenuClasses.Contains(className);

    /// <summary>系统菜单宿主（开始菜单/桌面右键菜单）：它是前台时说明系统菜单开着。</summary>
    public static bool IsShellMenuClass(string? className) => className is not null && ShellMenuClasses.Contains(className);

    /// <summary>这个前台不是"用户正在用的一个应用窗口"（shell 宿主 / 截图工具 / 遮罩类名）。</summary>
    public static bool IsNotAppForeground(string? process, string? className) =>
        IsShellHost(process) || IsCaptureTool(process) || IsOverlayClass(className);

    /// <summary>
    /// 外部应用的置顶浮动覆盖层（录屏控制条、悬浮工具条等）：置顶 + 工具窗/分层窗口，且不是系统外壳的
    /// 菜单/托盘类。普通应用窗口（例如被 Win+D 误置顶的 Chrome/ZCode）不带工具窗/分层样式，不能算在内——
    /// 那种窗口压到岛时仍要由岛顶回去；但这类覆盖层是真的来“抢顶边位置”的，应当让岛退避而不是互抢 z 序。
    /// </summary>
    public static bool IsTopmostFloatingOverlay(long exStyle, string? className) =>
        (exStyle & WS_EX_TOPMOST) != 0
        && (exStyle & (WS_EX_TOOLWINDOW | WS_EX_LAYERED)) != 0
        && !IsShellHostClass(className);

    /// <summary>
    /// 结构性判据：工具窗样式 **且** 无重定向位图 = 合成宿主画出来的覆盖层。
    /// 实测 Win11 截图工具的遮罩 ex=0x00200188（TOOLWINDOW|TOPMOST|WINDOWEDGE|NOREDIRECTIONBITMAP）；
    /// 真应用的全屏窗口（含窗口化游戏）不带 NOREDIRECTIONBITMAP，所以两个位同时出现只可能是覆盖层。
    /// 两个位要求同时成立是有意的：只按 TOOLWINDOW 判会把某些无边框全屏的播放器/游戏误伤。
    /// </summary>
    public static bool IsPassiveOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        return (ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_NOREDIRECTIONBITMAP) != 0;
    }
}

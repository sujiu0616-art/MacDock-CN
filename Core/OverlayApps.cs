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
    /// 要留给调用方自己判断（StripGuard 不藏它，全屏判定也认它是应用）。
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

    /// <summary>WS_EX_NOREDIRECTIONBITMAP：窗口自己用 DirectComposition 画，不经过 DWM 重定向位图。</summary>
    const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    public static bool IsShellHost(string? process) => process is not null && ShellHosts.Contains(process);

    public static bool IsCaptureTool(string? process) => process is not null && CaptureTools.Contains(process);

    public static bool IsOverlayClass(string? className) => className is not null && OverlayClasses.Contains(className);

    public static bool IsShellHostClass(string? className) => className is not null && ShellHostClasses.Contains(className);

    public static bool IsStartMenuClass(string? className) => className is not null && StartMenuClasses.Contains(className);

    /// <summary>这个前台不是"用户正在用的一个应用窗口"（shell 宿主 / 截图工具 / 遮罩类名）。</summary>
    public static bool IsNotAppForeground(string? process, string? className) =>
        IsShellHost(process) || IsCaptureTool(process) || IsOverlayClass(className);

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

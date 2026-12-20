using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// "屏幕上这个顶层窗口算不算一个用户在用的应用窗口" —— 全仓唯一判据。
///
/// 两个调用点共用（以前各写一套，口径漂了就对不上）：
/// <list type="bullet">
///   <item><see cref="WindowTracker"/>：Dock 追踪/归组哪些窗口（<c>requireNotMinimized: false</c>，
///   最小化的窗口仍要留在 Dock 上）；</item>
///   <item><c>DockWindow.AnyVisibleAppWindow</c>：桌面上还有没有应用窗口（<c>requireNotMinimized: true</c>，
///   最小化的窗口不算"离开了桌面"）。</item>
/// </list>
///
/// 口径照 Windows 任务栏：可见、没被 DWM 隐去、不是被拥有/工具/不可激活窗口（除非窗口自己声明
/// <c>WS_EX_APPWINDOW</c>）、有标题、尺寸非零、类名不在忽略名单里。
///
/// 2026-12-13 的坑（用户："无窗口桌面，dock 不能常驻了"）：NeriPlayer 的桌面歌词挂件窗口
/// （类 <c>moe.ouom.neriplayer.desktop-sic</c>，ex = <c>TOOLWINDOW|NOACTIVATE|LAYERED|TRANSPARENT</c>，
/// 15×15，但**有标题**）被旧的 <c>AnyVisibleAppWindow</c> 当成应用窗口 → 空桌面上"桌面上有窗口"恒为真
/// → 桌面锁永不生效 → Dock 一移开就收。任务栏自己从不收这种窗口，判据对齐就不再有这个洞。
/// </summary>
internal static class WindowRules
{
    /// <summary>
    /// 连"窗口"都不算的类：桌面/任务栏/输入法/COM 杂项。
    /// 名单沿用 <see cref="WindowTracker"/> 的历史口径，别随意加 —— 外壳弹出层那一类由
    /// <see cref="OverlayApps.IsShellHostClass"/> 管，两边别混。
    /// </summary>
    static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "OleDdeWndClass", "MSCTFIME UI", "IME", "CiceroUIWndFrame",
    };

    /// <summary>
    /// 本进程里需要被当成“普通应用窗口”的窗口（MacDock 设置窗口等）：
    /// 其余本进程窗口（Dock/背板/灵动岛/启动台/弹出菜单）继续被 ownPid 规则挡掉。
    /// </summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, byte> OwnUserWindows = new();

    public static void RegisterOwnAppWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) OwnUserWindows[hwnd] = 1;
    }

    public static void UnregisterOwnAppWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) OwnUserWindows.TryRemove(hwnd, out _);
    }

    /// <summary>类名是否在"根本不算窗口"的名单里。</summary>
    public static bool IsIgnoredClass(string? className) =>
        className is not null && IgnoredClasses.Contains(className);

    /// <summary>
    /// 纯样式判据（不碰 HWND，可单测）：按任务栏口径，这个窗口够不够格当"应用窗口"。
    /// 参数全是判断所需的最小事实，调用方负责采集。
    /// </summary>
    public static bool LooksLikeAppWindow(long exStyle, bool owned, bool hasTitle, bool cloaked, int width, int height,
        int minWidth = 0, int minHeight = 0)
    {
        // 被 DWM 隐去（已挂起 / 在别的虚拟桌面上）：屏幕上根本看不见，不能算"有窗口"
        if (cloaked) return false;

        // 自己声明过 WS_EX_APPWINDOW 的，工具窗/被拥有规则让路（少数应用就是这么让浮窗上任务栏的）
        if ((exStyle & WS_EX_APPWINDOW) == 0)
        {
            // 被拥有的窗口（对话框、附属窗）跟着宿主一起看，别让它单独充当"有应用窗口"
            if (owned) return false;
            // 工具窗 / 不可激活窗：托盘浮层、桌面挂件、输入法条、截图遮罩，全在这一类
            if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return false;
            // 无标题的多半是隐形辅助窗（消息窗、OLE 影子窗）
            if (!hasTitle) return false;
        }

        // 0×0 或负尺寸的不是"真窗口"：Electron 的 OleDdeWndClass、Qt 的影子窗都这样，点它们没反应
        return width > minWidth && height > minHeight;
    }

    /// <summary>
    /// 桌面判定用的最小尺寸（屏幕像素）：低于它的可见窗口一眼不是"用户开着的窗口"。
    /// 实测样本：Steam 的提示条 <c>SDL_app 237×39</c>（带 WS_EX_APPWINDOW，躲过了样式规则）、
    /// Dock 自己的唤醒带 <c>1707×162</c>（靠工具窗规则挡）、桌面挂件 <c>15×15</c>。
    /// 200×150 与 <c>DockWindow.IsOtherAppWindow</c> 判"用户切走全屏应用"的口径一致。
    /// </summary>
    public const int MinDesktopWidth = 200;
    public const int MinDesktopHeight = 150;

    /// <summary>
    /// 采集 HWND 上的事实再走 <see cref="LooksLikeAppWindow"/>。
    /// <paramref name="ownPid"/> 用来排掉本进程自己的窗口（Dock 自己、玻璃板、启动台）。
    /// <paramref name="requireNotMinimized"/>：桌面判定要 true（最小化 = 不在桌面上），追踪要 false。
    /// </summary>
    public static bool IsAppWindow(IntPtr hwnd, uint ownPid, bool requireNotMinimized,
        int minWidth = 0, int minHeight = 0)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
        if (requireNotMinimized && IsIconic(hwnd)) return false;

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == ownPid && !OwnUserWindows.ContainsKey(hwnd)) return false;
        if (IsIgnoredClass(GetClassName(hwnd))) return false;

        long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        bool owned = GetWindow(hwnd, GW_OWNER) != IntPtr.Zero;
        bool hasTitle = GetWindowTextLength(hwnd) > 0;
        bool cloaked = IsCloaked(hwnd);
        var rect = default(RECT);
        GetWindowRect(hwnd, out rect);
        return LooksLikeAppWindow(ex, owned, hasTitle, cloaked, rect.Width, rect.Height, minWidth, minHeight);
    }

    /// <summary>
    /// 桌面上有没有"应用窗口"（Dock 的桌面判定：没有就允许把 Dock 锁成常驻）。
    /// <paramref name="blocker"/> 返回第一个挡路的窗口，出问题时日志/自检可以直接说是谁。
    /// 比 <see cref="IsAppWindow"/> 多两道过滤：外壳类（开始菜单宿主、桌面右键菜单、托盘浮层常驻可见且带标题）
    /// 与最小尺寸（见 <see cref="MinDesktopWidth"/>）。
    /// </summary>
    public static bool DesktopHasAppWindow(uint ownPid, out IntPtr blocker)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsAppWindow(hwnd, ownPid, requireNotMinimized: true, MinDesktopWidth, MinDesktopHeight)) return true;
            if (OverlayApps.IsShellHostClass(GetClassName(hwnd))) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);

        blocker = found;
        return found != IntPtr.Zero;
    }

    /// <summary>排查用：这个窗口凭什么算"应用窗口"（进程 / 类名 / 尺寸 / 标题）。</summary>
    public static string Describe(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return "none";
        GetWindowThreadProcessId(hwnd, out uint pid);
        GetWindowRect(hwnd, out var rect);
        return $"{ProcessNames.Of(pid)}/{GetClassName(hwnd)} {rect.Width}x{rect.Height} title='{GetWindowTitle(hwnd)}'";
    }
}

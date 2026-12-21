using System.Runtime.InteropServices;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

internal enum TaskbarEdge { None, Left, Top, Right, Bottom }

internal readonly record struct TaskbarLayout(bool Present, TaskbarEdge Edge, int ThicknessPx, RECT Rect);
/// <summary>
/// Finds Explorer's own native taskbar window. This class only reads the shell state: MacDock
/// never hides, moves or restores the taskbar. The lookup is used to wait for Explorer at sign-in,
/// to re-register the Dock's app bar after an Explorer restart, and to yield when the native
/// taskbar occupies the same screen edge as the Dock.
/// </summary>
internal static class TaskbarState
{
    const string PrimaryClass = "Shell_TrayWnd";

    /// <summary>The Explorer process that owns the taskbar, or 0 while there is none.</summary>
    public static uint ExplorerProcessId()
    {
        var tray = FindExplorerTray();
        if (tray == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(tray, out uint pid);
        return pid;
    }

    /// <summary>Explorer's own taskbar. Other processes may own a window with the same class, so check the owner.</summary>
    public static IntPtr FindExplorerTray()
    {
        // Asked on every heartbeat while the Dock is shown: reuse the last answer while that window lives.
        if (_lastTray is { } last && IsWindow(last.Hwnd) && GetClassName(last.Hwnd) == PrimaryClass
            && GetWindowThreadProcessId(last.Hwnd, out uint lastPid) != 0 && lastPid == last.Pid)
            return last.Hwnd;

        var hwnd = IntPtr.Zero;
        while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, PrimaryClass, null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (IsExplorer(pid))
            {
                _lastTray = new FoundTray(hwnd, pid);
                return hwnd;
            }
        }
        _lastTray = null;
        return IntPtr.Zero;
    }

    sealed record FoundTray(IntPtr Hwnd, uint Pid);
    static volatile FoundTray? _lastTray;

    const string SecondaryClass = "Shell_SecondaryTrayWnd";

    /// <summary>
    /// 原生任务栏在指定显示器上停靠的边和厚度（物理像素）。自动隐藏时仍按停靠厚度返回，
    /// 调用方据此决定 Dock/岛的让位量，避免任务栏伸缩时上下跳。
    /// </summary>
    public static TaskbarLayout LayoutFor(Display display)
    {
        // 主任务栏：ABM_GETTASKBARPOS 给的是物理像素的停靠边与完整停靠矩形（自动隐藏也有效）。
        if (display.IsPrimary)
        {
            var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref data) != UIntPtr.Zero)
            {
                var edge = data.uEdge switch
                {
                    ABE_LEFT => TaskbarEdge.Left,
                    ABE_TOP => TaskbarEdge.Top,
                    ABE_RIGHT => TaskbarEdge.Right,
                    ABE_BOTTOM => TaskbarEdge.Bottom,
                    _ => TaskbarEdge.None,
                };
                int thickness = edge is TaskbarEdge.Top or TaskbarEdge.Bottom ? data.rc.Height : data.rc.Width;
                if (edge != TaskbarEdge.None && thickness > 0)
                    return new TaskbarLayout(true, edge, thickness, data.rc);
            }
        }

        // 副屏任务栏（Win11 “在所有显示器上显示任务栏”）：枚举 Shell_SecondaryTrayWnd，按所属显示器匹配。
        for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, SecondaryClass, null); h != IntPtr.Zero;
             h = FindWindowEx(IntPtr.Zero, h, SecondaryClass, null))
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (!IsExplorer(pid)) continue;
            IntPtr mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
            if (mon != display.Handle) continue;
            if (!GetWindowRect(h, out var rect)) continue;
            var edge = EdgeOf(rect, display.Bounds);
            int thickness = edge is TaskbarEdge.Top or TaskbarEdge.Bottom ? rect.Height : rect.Width;
            if (edge != TaskbarEdge.None && thickness > 0)
                return new TaskbarLayout(true, edge, thickness, rect);
        }

        // 副屏没找到窗口、但系统确实在主屏有任务栏：Win11 多屏任务栏通常与主屏同边同厚，按主屏兜底。
        if (!display.IsPrimary)
        {
            foreach (var d in Displays.All())
            {
                if (!d.IsPrimary) continue;
                var primary = LayoutFor(d);
                if (primary.Present && primary.Edge is TaskbarEdge.Top or TaskbarEdge.Bottom)
                    return primary with { Present = true };
            }
        }
        return default;
    }

    /// <summary>任务栏矩形贴近显示器哪条边（顶/底/左/右）；都不贴近返回 None。</summary>
    internal static TaskbarEdge EdgeOf(RECT rect, RECT bounds)
    {
        // 横条看上下边、竖条看左右边：左侧/右侧任务栏贯穿整屏高度，只比四边距离会和顶/底打平。
        if (rect.Width >= rect.Height)
        {
            int top = Math.Abs(rect.Top - bounds.Top);
            int bottom = Math.Abs(rect.Bottom - bounds.Bottom);
            int min = Math.Min(top, bottom);
            if (min > 8) return TaskbarEdge.None;
            return top <= bottom ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        }
        else
        {
            int left = Math.Abs(rect.Left - bounds.Left);
            int right = Math.Abs(rect.Right - bounds.Right);
            int min = Math.Min(left, right);
            if (min > 8) return TaskbarEdge.None;
            return left <= right ? TaskbarEdge.Left : TaskbarEdge.Right;
        }
    }

    /// <summary>Dock 与原生任务栏同边时，Dock 需要向内平移的物理像素（任务栏停靠厚度）；不同边为 0。</summary>
    public static int SameEdgeYieldPx(bool dockTop, TaskbarLayout taskbar) =>
        taskbar.Present && ((dockTop && taskbar.Edge == TaskbarEdge.Top) || (!dockTop && taskbar.Edge == TaskbarEdge.Bottom))
            ? taskbar.ThicknessPx
            : 0;

    static bool IsExplorer(uint pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}

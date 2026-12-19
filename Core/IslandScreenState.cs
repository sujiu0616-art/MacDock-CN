using System.Runtime.InteropServices;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// 岛所在屏的“被最大化/贴靠窗口压住”判定。用户定案（2026-12-20）：
///   · 岛所在显示器上的**任意**最大化应用窗口（不必是前台）都算；
///   · 贴靠窗口（IsWindowArranged、非 IsZoomed）只要贴着屏幕上沿、水平压在岛的常驻矩形上也算
///     （左右半屏、上两个象限等）；下方贴靠/不碰岛的窄条不算。
/// 真全屏仍走 DockWindow 的 _fullscreen 逻辑，不在这里重复判定。
/// </summary>
internal static class IslandScreenState
{
    /// <summary>贴靠窗口顶边允许比工作区上沿低的像素数（Windows 贴靠可能留 1px 边框）。</summary>
    public const int SnapTopSlackPx = 16;

    /// <summary>纯分类：这个窗口会不会挡住岛（maximized 任意位置都算；snapped 要求压在上沿的岛矩形上）。</summary>
    public static bool CoversIsland(bool maximized, bool snapped, RECT window, RECT workArea, RECT islandHome)
    {
        if (maximized) return true;
        if (!snapped) return false;
        return window.Top <= workArea.Top + SnapTopSlackPx
               && window.Bottom > islandHome.Top
               && window.Left < islandHome.Right && window.Right > islandHome.Left;
    }

    /// <summary>枚举显示器上的顶层窗口，找第一个构成覆盖的最大化/贴靠应用窗口。</summary>
    public static bool HasCoveringWindow(Display display, RECT islandHome, uint ownPid, out IntPtr culprit)
    {
        IntPtr found = IntPtr.Zero;
        bool covered = false;
        EnumWindows((hwnd, _) =>
        {
            if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) != display.Handle) return true;
            if (OverlayApps.IsShellHostClass(GetClassName(hwnd))) return true;
            if (!WindowRules.IsAppWindow(hwnd, ownPid, requireNotMinimized: true)) return true;
            bool maximized = IsZoomed(hwnd);
            bool snapped = !maximized && SafeIsWindowArranged(hwnd);
            if (!maximized && !snapped) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            if (!CoversIsland(maximized, snapped, rect, display.Work, islandHome)) return true;
            found = hwnd;
            covered = true;
            return false;
        }, IntPtr.Zero);
        culprit = found;
        return covered;
    }

    /// <summary>
    /// 退出最大化后的稳定判定：出现最大化立即算覆盖；最后一个最大化/贴靠消失后要连续稳定
    /// restoreSettleMs（按 120ms tick 约为两个采样点，约 120–240ms）才解除，避免窗口还原动画中闪一下；
    /// 期间再次出现最大化立即取消解除。系统关闭动画时 restoreSettleMs 传 0（立刻解除）。
    /// </summary>
    public sealed class CoverageLatch(int restoreSettleMs)
    {
        bool _covered;
        long _clearSince = -1;

        public bool Covered => _covered;
        public int RestoreSettleMs { get; } = Math.Max(0, restoreSettleMs);

        /// <summary>喂入一次检测结果；状态发生变化时返回 true。</summary>
        public bool Observe(bool detected, long nowMs)
        {
            if (detected)
            {
                _clearSince = -1;
                if (_covered) return false;
                _covered = true;
                return true;
            }
            if (!_covered) return false;
            if (RestoreSettleMs == 0)
            {
                _covered = false;
                return true;
            }
            if (_clearSince < 0)
            {
                _clearSince = nowMs;
                return false;
            }
            if (nowMs - _clearSince < RestoreSettleMs) return false;
            _covered = false;
            _clearSince = -1;
            return true;
        }

        public void Reset()
        {
            _covered = false;
            _clearSince = -1;
        }
    }

    /// <summary>Windows 系统“显示动画”开关（辅助功能/性能选项）；关闭时新加的滑出/稳定等待直接跳过。</summary>
    public static bool AnimationsEnabled()
    {
        try
        {
            var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
            return !SystemParametersInfo(SPI_GETANIMATION, info.cbSize, ref info, 0) || info.iMinAnimate != 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    const uint SPI_GETANIMATION = 0x0042;

    [StructLayout(LayoutKind.Sequential)]
    struct ANIMATIONINFO
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    [DllImport("user32.dll")]
    static extern bool SystemParametersInfo(uint action, uint param, ref ANIMATIONINFO info, uint winIni);

    static bool _isWindowArrangedMissing;

    /// <summary>Windows 11 的贴靠标记；Win10 没有这个导出时静默当 false（只认最大化）。</summary>
    [DllImport("user32.dll")]
    static extern bool IsWindowArranged(IntPtr hwnd);

    static bool SafeIsWindowArranged(IntPtr hwnd)
    {
        if (_isWindowArrangedMissing) return false;
        try
        {
            return IsWindowArranged(hwnd);
        }
        catch (EntryPointNotFoundException)
        {
            _isWindowArrangedMissing = true;
            return false;
        }
    }
}

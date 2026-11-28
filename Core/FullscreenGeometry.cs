using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// "这个窗口的矩形算不算盖满了整块屏幕"——全屏判定的几何部分，纯函数，方便单测。
///
/// 判据要两个方向都看：
///   · 允许比屏幕**小**几像素：有些播放器全屏会留 1~4px 边框；
///   · 只允许比屏幕**大**极少几像素：DWM 在 150% 缩放下的不可见边框是 11px，最大化窗口的矩形
///     因此是 (-11,-11) 2582x1622（四边都在屏幕外）。只检查"小于"方向的话最大化窗口照样通过，
///     于是最大化的「设置」被当成全屏、Dock 收了 6 秒（2026-11-29 实测：
///     <c>Fullscreen: True &lt;- ApplicationFrameHost class=ApplicationFrameWindow rect=(-11,-11) 2582x1622 title='设置'</c>）。
///     真全屏（F11 / 无边框游戏）的矩形等于屏幕，最多外扩一两像素。
/// </summary>
internal static class FullscreenGeometry
{
    /// <summary>矩形比屏幕小的容差（像素）。</summary>
    public const int InsideTolerance = 8;

    /// <summary>矩形比屏幕大的容差（像素）；再多就是最大化窗口的 DWM 不可见边框。</summary>
    public const int OutsideTolerance = 4;

    public static bool CoversScreen(RECT rect, RECT bounds)
    {
        const int inside = InsideTolerance;
        const int outside = OutsideTolerance;
        return rect.Left <= bounds.Left + inside && rect.Left >= bounds.Left - outside
               && rect.Top <= bounds.Top + inside && rect.Top >= bounds.Top - outside
               && rect.Right >= bounds.Right - inside && rect.Right <= bounds.Right + outside
               && rect.Bottom >= bounds.Bottom - inside && rect.Bottom <= bounds.Bottom + outside;
    }
}

namespace MacDock.Core;

/// <summary>
/// Pure show/hide gate for the music island. Media state (playing, paused linger, no track) is handled
/// separately inside MusicIslandWindow; this gate covers only desktop surfaces that must win over the pill.
/// Shell overlays are passed as "actually overlaps the pill", not "some shell UI exists": a tray overflow
/// at the bottom right must never make the top-centred island disappear.
/// </summary>
internal static class IslandVisibility
{
    /// <summary>
    /// 所在屏有最大化/压在岛上的贴靠窗口时，岛随顶部自动隐藏 Dock 显隐：Dock 从顶边露出到
    /// 约 12%（已越过初始弹簧段、玻璃板刚到屏边）时岛出现并跟着让位；收回时由 Minimal 退场接管
    /// （见 IslandMinimal，不依赖这个阈值硬切窗口）。
    /// </summary>
    public const double CoveredDockReveal = 0.12;

    public static bool CanShow(
        bool launchpadOpen,
        bool fullscreenApp,
        bool pausedSession,
        bool shellOverlayOverlapsPill,
        bool taskSwitcher,
        bool nativeTaskbarAtTop,
        bool captureOverlay,
        bool topDockRevealed)
        => !launchpadOpen && !fullscreenApp && !pausedSession && !shellOverlayOverlapsPill && !taskSwitcher
           && !nativeTaskbarAtTop && !captureOverlay && !topDockRevealed;

    /// <summary>最终窗口是否应该在屏幕上：基础门控 + 媒体活跃；最大化覆盖时还必须等 Dock 露出来。</summary>
    public static bool IsVisible(bool canShow, bool mediaActive, bool screenCovered, double dockReveal) =>
        canShow && mediaActive && (!screenCovered || dockReveal > CoveredDockReveal);

    /// <summary>
    /// 胶囊是否接受“点击展开”：显示着、没在退场/展开、滑出/收起弹簧已经稳定、形状已经稳定，
    /// 且 Dock 停在稳定状态（完全藏着或完全露出）；被最大化覆盖时必须停在 Dock 下方完全露出的位置。
    /// </summary>
    public static bool CanClickCapsule(
        bool shown,
        bool exiting,
        bool expanded,
        bool exitSettled,
        bool shapeSettled,
        bool screenCovered,
        double dockReveal)
    {
        if (!shown || exiting || expanded || !exitSettled || !shapeSettled) return false;
        bool dockAtRest = dockReveal <= 0.005 || dockReveal >= 0.995;
        if (!dockAtRest) return false;
        return !screenCovered || dockReveal >= 0.995;
    }
}

namespace MacDock.Core;

/// <summary>
/// Pure show/hide gate for the music island. Media state (playing, paused linger, no track) is handled
/// separately inside MusicIslandWindow; this gate covers only desktop surfaces that must win over the pill.
/// Shell overlays are passed as "actually overlaps the pill", not "some shell UI exists": a tray overflow
/// at the bottom right must never make the top-centred island disappear.
/// </summary>
internal static class IslandVisibility
{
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
}

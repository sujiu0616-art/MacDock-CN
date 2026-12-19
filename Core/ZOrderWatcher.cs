using System.Runtime.InteropServices;

namespace MacDock.Core;

/// <summary>
/// 窗口 z 序变化（EVENT_OBJECT_REORDER）的即时通知。
/// 有些置顶窗口（例如 ZCode 的 WS_EX_TOPMOST 窗口）在前台不变的情况下最大化/还原时，
/// Windows 会先把它排到置顶带最前，压住同样置顶的灵动岛；15ms 轮询仍会漏出 1–2 帧。
/// 这里在 z 序变化的同一轮消息处理里立刻回调，让岛在下一帧合成前重新回到置顶带最前。
/// SKIPOWNPROCESS：本进程自己的 SetWindowPos 不回调，避免递归。
/// </summary>
internal sealed class ZOrderWatcher : IDisposable
{
    const uint EVENT_OBJECT_REORDER = 0x8004;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    delegate void WinEventProc(IntPtr hook, uint eventId, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventProc callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    readonly Action _onReorder;
    WinEventProc? _proc;
    IntPtr _hook;

    public ZOrderWatcher(Action onReorder) => _onReorder = onReorder;

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _proc ??= OnEvent;
        _hook = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_hook == IntPtr.Zero) Log.Info("ZOrderWatcher: the hook was refused");
    }

    void OnEvent(IntPtr hook, uint eventId, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            _onReorder();
        }
        catch (Exception)
        {
            // 钩子里不许抛
        }
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
    }
}

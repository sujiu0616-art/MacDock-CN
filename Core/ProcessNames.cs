namespace MacDock.Core;

/// <summary>
/// pid → 进程名，带 1 秒缓存。
///
/// 为什么要有缓存：全屏判定每 120ms 跑一次，1 秒就是 8 次 `Process.GetProcessById`（每次开一个进程句柄）；
/// 系统忙的时候这条路径会明显拖慢 UI 线程。同一份实现以前抄了两遍（`DockWindow.ProcessNameOf`
/// 有缓存、`InteractionWatchdog.ProcessName` 没有），现在只有这一处（2026-11-29 审计）。
/// </summary>
internal static class ProcessNames
{
    static readonly Dictionary<uint, (string Name, long At)> Cache = new();
    static readonly object Gate = new();

    /// <summary>取进程名；进程已退出或无权访问时返回 "?"。</summary>
    public static string Of(uint pid)
    {
        long now = Environment.TickCount64;
        lock (Gate)
        {
            if (Cache.TryGetValue(pid, out var cached) && now - cached.At < 1000) return cached.Name;
        }

        string name;
        try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
        catch (Exception) { name = "?"; }

        lock (Gate)
        {
            if (Cache.Count > 256) Cache.Clear();
            Cache[pid] = (name, now);
        }
        return name;
    }
}

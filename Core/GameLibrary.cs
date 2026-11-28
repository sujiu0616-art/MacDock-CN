using Microsoft.Win32;

namespace MacDock.Core;

/// <summary>
/// "这是个游戏"的判据。
///
/// 窗口化的游戏没有任何几何特征可用：不是全屏（<c>_fullscreen</c> 判不出来）、也不一定是最大化，
/// 但 Xbox Game Bar / Game DVR 认得出它们 —— 它认过的游戏 exe 会落进
/// <c>HKCU\System\GameConfigStore\Children\&lt;guid&gt;\MatchedExeFullPath</c>（REG_SZ，带 LastAccessed/TitleId）。
/// 这里直接复用 Game Bar 那份名单，再并上用户在游戏图标右键里手标的几个
/// （<see cref="DockSettings.GameApps"/>，用于 Game Bar 没收录的程序）。
///
/// 名单在注册表里可能在游戏首次启动后才出现，所以按 <see cref="TtlMs"/> 过期重读；
/// 前台每次切换都会问一次，命中缓存时是纯内存比较。
/// </summary>
internal static class GameLibrary
{
    const string ChildrenKey = @"System\GameConfigStore\Children";

    /// <summary>名单多久重读一次（Game Bar 刚认出的新游戏最多这么久之后生效）。</summary>
    const long TtlMs = 5 * 60_000;

    static HashSet<string> _gameBar = new(StringComparer.OrdinalIgnoreCase);
    static long _readAt;
    static int _gameBarCount;

    /// <summary>Game Bar 认过的游戏 exe 个数（看日志/诊断用，不含手动名单）。</summary>
    public static int GameBarCount
    {
        get
        {
            Refresh();
            return _gameBarCount;
        }
    }

    /// <summary>Game Bar 名册里的 exe，逗号分隔（只给日志用，太长时截断）。</summary>
    public static string Describe()
    {
        Refresh();
        if (_gameBarCount == 0) return "(none)";
        var names = _gameBar.Select(System.IO.Path.GetFileName).OrderBy(n => n).ToList();
        int shown = Math.Min(names.Count, 8);
        string text = string.Join(", ", names.Take(shown));
        return names.Count > shown ? $"{text}, … ({names.Count} total)" : text;
    }

    /// <summary>
    /// <paramref name="exe"/> 是不是游戏：Game Bar 名册里有它，或者用户在 Dock 里手标过。
    /// 路径按完整路径比较（不按文件名 —— 一堆程序都叫 launcher.exe）。
    /// </summary>
    public static bool IsGame(string? exe, IReadOnlyList<string> manual)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        if (manual.Any(m => string.Equals(m, exe, StringComparison.OrdinalIgnoreCase))) return true;

        Refresh();
        return _gameBar.Contains(exe);
    }

    /// <summary>只查 Game Bar 名册（不看手动名单）：右键菜单用它区分"已经自动认出来了"和"要我自己标"。</summary>
    public static bool IsGameBar(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        Refresh();
        return _gameBar.Contains(exe);
    }

    /// <summary>手动名单变化（用户在右键菜单里勾掉一个）后不必等 TTL，立刻按新名单判断。</summary>
    public static void Invalidate() => _readAt = 0;

    static void Refresh()
    {
        long now = Environment.TickCount64;
        if (_readAt != 0 && now - _readAt < TtlMs) return;
        _readAt = now;

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(ChildrenKey);
            if (children is not null)
            {
                foreach (var name in children.GetSubKeyNames())
                {
                    using var child = children.OpenSubKey(name);
                    if (child?.GetValue("MatchedExeFullPath") is string path && path.Length > 0)
                        found.Add(path);
                }
            }
        }
        catch (Exception ex)
        {
            // 读不到就按"没有 Game Bar 名单"走，手标名单照常有效。
            Log.Error(ex, "Reading the Game Bar game list");
        }

        if (found.Count != _gameBarCount)
            Log.Info($"GameLibrary: Game Bar 认出 {found.Count} 个游戏 exe - {DescribeRaw(found)}");
        _gameBar = found;
        _gameBarCount = found.Count;
    }

    static string DescribeRaw(HashSet<string> set)
    {
        if (set.Count == 0) return "(none)";
        var names = set.Select(System.IO.Path.GetFileName).OrderBy(n => n).ToList();
        int shown = Math.Min(names.Count, 8);
        string text = string.Join(", ", names.Take(shown));
        return names.Count > shown ? $"{text}, …" : text;
    }
}

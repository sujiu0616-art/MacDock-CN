namespace MacDock.Core;

/// <summary>
/// 手动加入启动台（Explorer 右键「添加到启动台」→ <c>--add-to-launchpad</c>）的持久化与去重。
///
/// 启动台默认内容来自开始菜单 / 打包应用 / 注册表扫描；这里只把用户额外加入的条目存进
/// <see cref="DockConfig.LaunchpadItems"/>，展示时再由 <see cref="Merge"/> 合并到扫描结果里。
/// 合并和加入都按「目标字符串相同或 <see cref="AppIdentity"/> 相同」判重：同一个程序已经在
/// 启动台里（开始菜单扫出来的、打包应用、或之前手动加过）就不再添加，避免出现重复格子。
/// 写入走配置自身的原子保存；保存失败时不广播重载、不留下半截条目。
/// </summary>
internal static class LaunchpadPins
{
    public static bool SameEntry(LaunchpadEntry entry, string target) =>
        SameTarget(entry.Shortcut, target)
        || (!string.IsNullOrWhiteSpace(entry.Target) && SameTarget(entry.Target, target));

    static bool SameTarget(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            || AppIdentity.FromTarget(a).Matches(AppIdentity.FromTarget(b)));

    public static LaunchpadEntry? Find(IEnumerable<LaunchpadEntry> entries, string target) =>
        entries.FirstOrDefault(e => SameEntry(e, target));

    /// <summary>
    /// 把配置里手动加入的启动台条目合并进扫描结果：按目标/应用身份跳过已经存在的；
    /// 目标已经不在磁盘上的条目忽略（应用被卸载后不再挂着一个打不开的格子）。
    /// </summary>
    public static List<LaunchpadEntry> Merge(IReadOnlyList<LaunchpadEntry> entries, IReadOnlyList<DockItemConfig>? pinned = null)
    {
        pinned ??= DockConfig.LoadOrCreate().LaunchpadItems;
        if (pinned is null || pinned.Count == 0) return entries as List<LaunchpadEntry> ?? entries.ToList();
        var result = new List<LaunchpadEntry>(entries);
        int added = 0;
        foreach (var item in pinned)
        {
            var target = NormalizeStoredTarget(item.Target);
            if (target.Length == 0 || !TargetPresent(target)) continue;
            if (Find(result, target) is not null) continue;
            var name = string.IsNullOrWhiteSpace(item.Name) ? PinnedEntries.DisplayName(target) : item.Name.Trim();
            if (name.Length == 0) continue;
            result.Add(CreateEntry(name, target, custom: true));
            added++;
        }
        if (added > 0)
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>
    /// 批量加入启动台，返回真正新增的条数。<paramref name="existing"/> 是被判为“启动台里已经有了”而跳过的数量；
    /// 没有有效目标返回 -2，配置保存失败返回 -1（磁盘上的旧配置保持不变）。
    /// </summary>
    public static int Pin(IEnumerable<string> paths, out int existing)
    {
        existing = 0;
        var targets = new List<string>();
        foreach (var raw in paths)
        {
            var target = ShellItems.NormalizeAppTarget(raw);
            if (!ShellItems.IsAppTarget(target)) continue;
            try
            {
                if (File.Exists(target) || Directory.Exists(target)) target = Path.GetFullPath(target);
            }
            catch (Exception) { /* keep the normalized string */ }
            if (!targets.Contains(target, StringComparer.OrdinalIgnoreCase)) targets.Add(target);
        }
        if (targets.Count == 0) return -2;

        // 当前启动台实际会显示的内容（开始菜单 / 打包应用 / 注册表 + 已加入的自定义项）：
        // 已经在里面的直接跳过，不要重复加。扫描出错时退回到只查手动加入项，至少不重复加已有的。
        List<LaunchpadEntry> current;
        try { current = LaunchpadModel.Scan(); }
        catch (Exception ex)
        {
            Log.Error(ex, "Scanning the Launchpad before pinning");
            current = Merge([]);
        }
        var config = DockConfig.LoadOrCreate();
        int added = 0;
        foreach (var target in targets)
        {
            if (Find(current, target) is not null)
            {
                existing++;
                Log.Info($"Launchpad pin skipped (already present): {target}");
                continue;
            }
            var name = PinnedEntries.DisplayName(target);
            if (string.IsNullOrWhiteSpace(name)) name = target;
            var entry = CreateEntry(name, target, custom: true);
            current.Add(entry);
            config.LaunchpadItems.Add(new DockItemConfig { Name = name, Target = target });
            Log.Info($"Launchpad pinned: {target}");
            added++;
        }
        if (added == 0) return 0;
        if (!config.Save()) return -1;
        CommandLine.RequestReload();
        return added;
    }

    /// <summary>移除一条手动加入启动台的条目（只动手动加入的，不碰开始菜单扫描结果）。</summary>
    public static bool Unpin(string target)
    {
        var config = DockConfig.LoadOrCreate();
        int removed = config.LaunchpadItems.RemoveAll(item => SameTarget(NormalizeStoredTarget(item.Target), target));
        if (removed == 0) return false;
        if (!config.Save()) return false;
        Log.Info($"Launchpad unpinned: {target}");
        CommandLine.RequestReload();
        return true;
    }

    static string NormalizeStoredTarget(string? target) =>
        (target ?? "").Trim().Trim('"');

    static bool TargetPresent(string target) => TargetProbe.Exists(target);

    static LaunchpadEntry CreateEntry(string name, string target, bool custom)
    {
        string? hint = null;
        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("::", StringComparison.Ordinal))
            hint = target;
        else if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            hint = AppIdentity.FromTarget(target).ExePath;   // 解得出 exe 就带上，图标样式匹配才一致
        else
            hint = target;
        return new LaunchpadEntry(name, target, hint, custom);
    }
}

namespace MacDock.Core;

/// <summary>
/// 固定项的增删改：启动台的右键「选项」和 Explorer 的「添加到拓展坞」都走这里。
///
/// 为什么不能直接改内存里的 Dock 列表：启动台可能跑在独立的 <c>--launchpad</c> 进程里（那里连
/// DockWindow 都没有）。所以这些动作一律走 <see cref="DockConfig.TryUpdate"/> 在跨进程锁内“读最新 → 改 → 原子存盘”，
/// 成功落盘后再广播重载，由运行中的 Dock 自己重载。
/// 判据和 <see cref="CommandLine.AddToDock"/> 是同一份：目标字符串相同，或者 <see cref="AppIdentity"/> 相同。
/// </summary>
internal static class PinnedEntries
{
    /// <summary>配置里对应这条目标的固定项；没固定就是 null。</summary>
    public static DockItemConfig? Find(DockConfig config, string target) =>
        config.Items.FirstOrDefault(item => SameEntry(item.Target, target));

    static bool SameEntry(string pinned, string target) => AppTargets.Same(pinned, target);

    /// <summary>
    /// 批量加入固定项：正数 = 真正新增的条数；0 = 已经在里面（不算失败）；
    /// <b>-1 = 配置保存失败（未写入，也未广播重载）</b>。
    /// </summary>
    public static int Pin(IEnumerable<string> targets)
    {
        var list = targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return 0;

        // 慢的名字解析放锁外先做，锁内只做去重和追加。
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in list) names[t] = DisplayName(t);

        var addedTargets = new List<string>();
        bool ok = DockConfig.TryUpdate(config =>
        {
            foreach (var target in list)
            {
                if (Find(config, target) is not null) continue;
                config.Items.Add(new DockItemConfig { Name = names[target], Target = target });
                addedTargets.Add(target);
            }
            return addedTargets.Count > 0;
        });

        if (!ok)
        {
            Log.Info("Pinned: failed to save configuration; dock unchanged");
            return -1;
        }
        foreach (var target in addedTargets) Log.Info($"Pinned: {target}");
        if (addedTargets.Count > 0) CommandLine.RequestReload();
        return addedTargets.Count;
    }

    public static bool Unpin(string target)
    {
        int removed = 0;
        bool ok = DockConfig.TryUpdate(config =>
        {
            removed = config.Items.RemoveAll(item => SameEntry(item.Target, target));
            return removed > 0;
        });
        if (!ok || removed == 0) return false;
        Log.Info($"Unpinned: {target}");
        CommandLine.RequestReload();
        return true;
    }

    /// <summary>
    /// 改一项固定项的属性。它不在 Dock 里就什么都不做 —— 图标设置走 <see cref="AppOverrides"/>。
    /// 只有配置真实写入成功才广播重载并返回 true。
    /// </summary>
    public static bool Update(string target, Action<DockItemConfig> change)
    {
        bool found = false;
        bool ok = DockConfig.TryUpdate(config =>
        {
            if (Find(config, target) is not { } item) return false;
            change(item);
            found = true;
            return true;
        });
        if (!ok || !found) return false;
        CommandLine.RequestReload();
        return true;
    }

    /// <summary>
    /// 文件用不带扩展名的文件名（"Code"），文件夹用自己的名字；打包应用这种没有路径的解析名
    /// 问 shell 要显示名（"ChatGPT"、"设置"）。
    /// </summary>
    public static string DisplayName(string target)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(target);
        if (!string.IsNullOrWhiteSpace(name) && (System.IO.File.Exists(target) || Directory.Exists(target))) return name;
        return ShellItems.DisplayName(target) ?? name;
    }
}

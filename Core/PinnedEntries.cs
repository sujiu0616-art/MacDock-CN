namespace MacDock.Core;

/// <summary>
/// 固定项的增删改：启动台的右键「选项」和 Explorer 的「添加到拓展坞」都走这里。
///
/// 为什么不能直接改内存里的 Dock 列表：启动台可能跑在独立的 <c>--launchpad</c> 进程里（那里连
/// DockWindow 都没有）。所以这些动作一律"读配置 → 改 → 存盘 → 广播"，由运行中的 Dock 自己重载。
/// 判据和 <see cref="CommandLine.AddToDock"/> 是同一份：目标字符串相同，或者 <see cref="AppIdentity"/> 相同
/// —— 后者让同一个程序的不同写法（exe 路径 / 快捷方式 / AUMID）不会被当成两条。
/// </summary>
internal static class PinnedEntries
{
    /// <summary>配置里对应这条目标的固定项；没固定就是 null。</summary>
    public static DockItemConfig? Find(DockConfig config, string target) =>
        config.Items.FirstOrDefault(item => SameEntry(item.Target, target));

    static bool SameEntry(string pinned, string target) =>
        string.Equals(pinned, target, StringComparison.OrdinalIgnoreCase)
        || AppIdentity.FromTarget(pinned).Matches(AppIdentity.FromTarget(target));

    /// <summary>批量加入固定项，返回真正新增的条数（已在里面的跳过：不算失败）。</summary>
    public static int Pin(IEnumerable<string> targets)
    {
        var config = DockConfig.LoadOrCreate();
        int added = 0;
        foreach (var target in targets)
        {
            if (Find(config, target) is not null) continue;
            config.Items.Add(new DockItemConfig { Name = DisplayName(target), Target = target });
            added++;
            Log.Info($"Pinned: {target}");
        }
        if (added > 0) Save(config);
        return added;
    }

    public static bool Unpin(string target)
    {
        var config = DockConfig.LoadOrCreate();
        if (Find(config, target) is not { } item) return false;
        config.Items.Remove(item);
        Log.Info($"Unpinned: {target}");
        Save(config);
        return true;
    }

    /// <summary>
    /// 改一项固定项的属性（登录时打开 / 以管理员运行）。它不在 Dock 里就什么都不做 ——
    /// 图标设置走 <see cref="AppOverrides"/>，不会顺手把人固定进来。
    /// </summary>
    public static bool Update(string target, Action<DockItemConfig> change)
    {
        var config = DockConfig.LoadOrCreate();
        if (Find(config, target) is not { } item) return false;
        change(item);
        Save(config);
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

    static void Save(DockConfig config)
    {
        config.Save();
        CommandLine.RequestReload();
    }
}

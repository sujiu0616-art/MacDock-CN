namespace MacDock.Core;

/// <summary>
/// 逐应用的设置动作：图标样式 / 自定义图标 / 登录时启动 / 以管理员身份运行。
///
/// 两个约束：
///   1. **只改应用自己的设置，不动 <see cref="DockConfig.Items"/>** —— 改一项不该顺手把应用固定进 Dock
///      （用户："不是改变图标之后就必须保留在拓展坞"）；在不在 Dock 里只由「添加到拓展坞 / 在程序坞中保留」决定。
///   2. 启动台可能跑在 <c>--launchpad</c> 的独立进程里，所以一律走 <see cref="DockConfig.TryUpdate"/> 原子写入，
///      成功落盘后广播重载，运行中的 Dock 自己重读。
/// </summary>
internal static class AppOverrides
{
    /// <summary>换底板样式（null = 跟随默认规则）。</summary>
    public static void SetStyle(string target, string? style) =>
        Set(target, entry => entry.IconStyle = style);

    /// <summary>换自定义图标文件（null = 恢复程序自己的图标）。</summary>
    public static void SetPath(string target, string? path) =>
        Set(target, entry => entry.IconPath = path);

    /// <summary>登录时启动这个应用（和它是否固定在 Dock 里无关）。</summary>
    public static void SetOpenAtStart(string target, bool on) =>
        Set(target, entry => entry.OpenAtStart = on);

    /// <summary>点这个应用的图标时始终以管理员身份启动（UAC 会弹一次确认）。</summary>
    public static void SetRunAsAdmin(string target, bool on) =>
        Set(target, entry => entry.RunAsAdmin = on);

    /// <summary>删掉这条应用的设置。</summary>
    public static void Remove(string target)
    {
        int removed = 0;
        bool ok = DockConfig.TryUpdate(config =>
        {
            removed = config.RemoveAppOverride(target);
            return removed > 0;
        });
        if (ok && removed > 0) CommandLine.RequestReload();
    }

    static void Set(string target, Action<AppOverride> change)
    {
        bool ok = DockConfig.TryUpdate(config =>
        {
            var entry = config.AppOverrideFor(target);
            if (entry is null)
            {
                entry = new AppOverride { Target = target };
                config.AppOverrides.Add(entry);
            }
            change(entry);
            if (entry.IsEmpty) config.AppOverrides.RemoveAll(o => AppTargets.Same(o.Target, target));
            else config.AppOverrides.RemoveAll(o => !ReferenceEquals(o, entry) && AppTargets.Same(o.Target, target));
            return true;
        });
        if (ok) CommandLine.RequestReload();
        else Log.Info($"AppOverrides: failed to save settings for {target}");
    }
}

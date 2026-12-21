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
        entry.IsWebApp
            ? WebApps.SameUrl(entry.WebUrl, target) || WebApps.SameUrl(entry.Shortcut, target)
            : SameTarget(entry.Shortcut, target)
              || (!string.IsNullOrWhiteSpace(entry.Target) && SameTarget(entry.Target, target));

    static bool SameTarget(string? a, string? b) => AppTargets.Same(a, b);

    public static LaunchpadEntry? Find(IEnumerable<LaunchpadEntry> entries, string target) =>
        entries.FirstOrDefault(e => SameEntry(e, target));

    /// <summary>
    /// 把配置里手动加入的启动台条目合并进扫描结果：按目标/应用身份跳过已经存在的；
    /// 目标已经不在磁盘上的条目忽略（应用被卸载后不再挂着一个打不开的格子）。
    /// </summary>
    public static List<LaunchpadEntry> Merge(IReadOnlyList<LaunchpadEntry> entries, IReadOnlyList<DockItemConfig>? pinned = null, bool fast = false)
    {
        pinned ??= DockConfig.LoadOrCreate().LaunchpadItems;
        if (pinned is null || pinned.Count == 0) return entries as List<LaunchpadEntry> ?? entries.ToList();
        var result = new List<LaunchpadEntry>(entries);
        int added = 0;
        foreach (var item in pinned)
        {
            if (!string.IsNullOrWhiteSpace(item.Url))
            {
                if (!WebApps.TryNormalizeUrl(item.Url, out string url)) continue;
                if (result.Any(e => e.IsWebApp && WebApps.SameUrl(e.WebUrl, url))) continue;
                string name = WebAppDisplayName(item.Name, url);
                string icon = !string.IsNullOrWhiteSpace(item.IconPath) ? item.IconPath! : WebApps.IconPathFor(url);
                result.Add(CreateWebEntry(name, url, icon, custom: true));
                added++;
                continue;
            }
            var target = NormalizeStoredTarget(item.Target);
            if (target.Length == 0 || !TargetPresent(target, fast)) continue;
            var display = string.IsNullOrWhiteSpace(item.Name) ? PinnedEntries.DisplayName(target) : item.Name.Trim();
            if (display.Length == 0) continue;
            if (Find(result, target, display, fast) is not null) continue;
            result.Add(CreateEntry(display, target, custom: true));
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

    /// <summary>网页应用是否已经固定在程序坞里。</summary>
    public static bool IsWebAppInDock(string? url)
    {
        if (!WebApps.TryNormalizeUrl(url, out string normalized)) return false;
        var config = DockConfig.LoadOrCreate();
        return config.Items.Any(i => WebApps.SameUrl(WebApps.UrlOf(i), normalized));
    }

    /// <summary>把启动台里的网页应用固定到程序坞（保留启动台条目，图标用已缓存的网站图标）。</summary>
    public static bool PinWebAppToDock(LaunchpadEntry entry) =>
        PinWebAppToDock(entry.Name, entry.WebUrl, entry.IconPath);

    /// <summary>按名称/网址直接固定网页应用到程序坞（添加对话框的“同时添加到拓展坞”用）。</summary>
    public static bool PinWebAppToDock(string? name, string? url, string? iconPath = null)
    {
        if (!WebApps.TryNormalizeUrl(url, out string normalized)) return false;
        if (IsWebAppInDock(normalized)) return false;
        var config = DockConfig.LoadOrCreate();
        string display = !string.IsNullOrWhiteSpace(name) ? name.Trim() : normalized;
        string icon = !string.IsNullOrWhiteSpace(iconPath) ? iconPath! : WebApps.IconPathFor(normalized);
        config.Items.Add(new DockItemConfig
        {
            Name = display,
            Target = normalized,
            Url = normalized,
            IconPath = icon,
            IconStyle = "raw",
        });
        if (!config.Save()) return false;
        Log.Info($"Web app pinned to Dock: {display} -> {normalized}");
        CommandLine.RequestReload();
        return true;
    }

    /// <summary>只从程序坞移除网页应用固定项（保留启动台条目和图标缓存）。</summary>
    public static bool UnpinWebAppFromDock(string? url)
    {
        if (!WebApps.TryNormalizeUrl(url, out string normalized)) return false;
        var config = DockConfig.LoadOrCreate();
        int removed = config.Items.RemoveAll(i => WebApps.SameUrl(WebApps.UrlOf(i), normalized));
        if (removed == 0) return false;
        if (!config.Save()) return false;
        Log.Info($"Web app unpinned from Dock: {normalized}");
        CommandLine.RequestReload();
        return true;
    }

    /// <summary>网页应用是否已经在启动台/旧 Dock 配置里（按网址去重）。</summary>
    public static bool WebAppExists(string? url)
    {
        if (!WebApps.TryNormalizeUrl(url, out string normalized)) return false;
        var config = DockConfig.LoadOrCreate();
        if (config.LaunchpadItems.Any(i => WebApps.SameUrl(i.Url, normalized) || WebApps.SameUrl(i.Target, normalized)))
            return true;
        return config.Items.Any(i => WebApps.SameUrl(WebApps.UrlOf(i), normalized));
    }

    /// <summary>把网页应用加入启动台；已存在返回 0 且 duplicated=true，写入失败返回 -1。</summary>
    public static int AddWebApp(string name, string url, string iconPath, out bool duplicated)
    {
        duplicated = false;
        if (!WebApps.TryNormalizeUrl(url, out string normalized)) return -2;
        name = WebAppDisplayName(name, normalized);
        if (WebAppExists(normalized)) { duplicated = true; return 0; }
        var config = DockConfig.LoadOrCreate();
        config.LaunchpadItems.Add(new DockItemConfig
        {
            Name = name,
            Target = normalized,
            Url = normalized,
            IconPath = iconPath,
            IconStyle = "raw",
        });
        if (!config.Save()) return -1;
        Log.Info($"Launchpad web app added: {name} -> {normalized}");
        CommandLine.RequestReload();
        return 1;
    }

    /// <summary>移除网页应用：同时清掉启动台手动条目、旧版 Dock 网页固定项和缓存图标。</summary>
    public static bool RemoveWebApp(string? url)
    {
        if (!WebApps.TryNormalizeUrl(url, out string normalized)) return false;
        var config = DockConfig.LoadOrCreate();
        var icons = new List<string>();
        int removed = 0;
        for (int i = config.LaunchpadItems.Count - 1; i >= 0; i--)
        {
            var item = config.LaunchpadItems[i];
            if (WebApps.SameUrl(item.Url, normalized) || WebApps.SameUrl(item.Target, normalized))
            {
                if (!string.IsNullOrWhiteSpace(item.IconPath)) icons.Add(item.IconPath!);
                config.LaunchpadItems.RemoveAt(i);
                removed++;
            }
        }
        for (int i = config.Items.Count - 1; i >= 0; i--)
        {
            var item = config.Items[i];
            if (WebApps.SameUrl(WebApps.UrlOf(item), normalized))
            {
                if (!string.IsNullOrWhiteSpace(item.IconPath)) icons.Add(item.IconPath!);
                config.Items.RemoveAt(i);
                removed++;
            }
        }
        if (removed == 0)
        {
            WebApps.DeleteCachedIcon(WebApps.IconPathFor(normalized));
            return false;
        }
        if (!config.Save()) return false;
        icons.Add(WebApps.IconPathFor(normalized));
        foreach (var icon in icons.Distinct(StringComparer.OrdinalIgnoreCase)) WebApps.DeleteCachedIcon(icon);
        Log.Info($"Web app removed: {normalized} ({removed} entr{(removed == 1 ? "y" : "ies")})");
        CommandLine.RequestReload();
        return true;
    }

    static string WebAppDisplayName(string? name, string url)
    {
        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : url;
    }

    static LaunchpadEntry CreateWebEntry(string name, string url, string? iconPath, bool custom) =>
        new(name, url, url, custom, webUrl: url, iconPath: iconPath);

    /// <summary>清掉启动台手动条目里目标已经不存在（应用卸载/快捷方式失效）的本地应用，避免残留配置。</summary>
    public static int PruneUnavailable()
    {
        try
        {
            var config = DockConfig.LoadOrCreate();
            var gone = config.LaunchpadItems
                .Where(i => string.IsNullOrWhiteSpace(i.Url) && !TargetPresent(NormalizeStoredTarget(i.Target)))
                .ToList();
            if (gone.Count == 0) return 0;
            foreach (var item in gone)
                if (!string.IsNullOrWhiteSpace(item.IconPath)) WebApps.DeleteCachedIcon(item.IconPath);
            config.LaunchpadItems.RemoveAll(i => gone.Contains(i));
            if (!config.Save()) return 0;
            Log.Info($"Launchpad: pruned {gone.Count} unavailable custom item(s)");
            return gone.Count;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Pruning unavailable Launchpad items");
            return 0;
        }
    }

    static string NormalizeStoredTarget(string? target) =>
        (target ?? "").Trim().Trim('"');

    /// <summary>启动台首帧用的快速路径：只比路径/名字，不碰 shell COM；完整去重留给后台扫描。</summary>
    static LaunchpadEntry? Find(IReadOnlyList<LaunchpadEntry> entries, string target, string display, bool fast)
    {
        if (!fast) return entries.FirstOrDefault(e => SameEntry(e, target));
        string? full = FullPath(target);
        string? name = AppTargets.NormalizeName(display);
        foreach (var e in entries)
        {
            if (e.IsWebApp) continue;
            if (string.Equals(e.Shortcut, target, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(e.Target) && string.Equals(e.Target, target, StringComparison.OrdinalIgnoreCase))) return e;
            if (full is not null
                && (string.Equals(FullPath(e.Shortcut), full, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(e.Target) && string.Equals(FullPath(e.Target), full, StringComparison.OrdinalIgnoreCase)))) return e;
            if (name is not null && string.Equals(AppTargets.NormalizeName(e.Name), name, StringComparison.OrdinalIgnoreCase)) return e;
        }
        return null;
    }

    static string? FullPath(string target)
    {
        try { return System.IO.Path.IsPathFullyQualified(target) ? System.IO.Path.GetFullPath(target) : null; }
        catch (Exception) { return null; }
    }

    static bool TargetPresent(string target, bool fast = false)
    {
        if (!fast) return TargetProbe.Exists(target);
        string text = target.Trim().Trim('"');
        if (text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("::", StringComparison.Ordinal)) return true;
        return System.IO.File.Exists(text) || System.IO.Directory.Exists(text);
    }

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

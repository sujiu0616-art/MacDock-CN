using System.Runtime.InteropServices;
using System.Windows.Media;

namespace MacDock.Core;

/// <summary>
/// 启动台里的一个应用：开始菜单里的那条快捷方式、它的图标、以及搜索要比对的几串文字。
/// 名字、去标点的小写名和首字母串都在构造时算好，输入搜索时就不用每敲一个字重新算拼音。
/// </summary>
internal sealed class LaunchpadEntry
{
    public LaunchpadEntry(string name, string shortcut, string? target = null, bool custom = false,
        string? webUrl = null, string? iconPath = null)
    {
        Name = name;
        Shortcut = shortcut;
        Target = target;
        IsCustom = custom;
        WebUrl = webUrl;
        IconPath = iconPath;
        Lowered = name.ToLowerInvariant();
        Letters = KeepLetters(Lowered);
        Initials = PinyinIndex.Initials(name);
    }

    /// <summary>用户从 Explorer 右键「添加到启动台」手动加入的条目（可在启动台里右键移除）。</summary>
    public bool IsCustom { get; }

    /// <summary>图标下面显示的名字（快捷方式去掉 .lnk 的文件名，开始菜单也是这么显示的）。</summary>
    public string Name { get; }

    /// <summary>
    /// 拿什么启动 / 取图标：开始菜单里那条 .lnk，或者打包应用的解析名
    /// （<c>shell:AppsFolder\&lt;AUMID&gt;</c>，Store / MSIX 应用在开始菜单目录里没有 .lnk）。
    /// </summary>
    public string Shortcut { get; }

    /// <summary>这一条不是磁盘上的快捷方式，而是 shell 命名空间项（打包应用）。</summary>
    public bool IsShellItem => !IsWebApp && (Shortcut.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                               || Shortcut.StartsWith("::", StringComparison.Ordinal));

    /// <summary>网页应用（不走本地 shell 图标/定位，点击用浏览器 --app=URL 打开）。</summary>
    public string? WebUrl { get; }
    public bool IsWebApp => !string.IsNullOrWhiteSpace(WebUrl);
    /// <summary>网页应用缓存的网站图标文件（或自定义图标文件）。</summary>
    public string? IconPath { get; }

    /// <summary>
    /// 快捷方式解析出来的真实目标（exe 路径，UWP 条目为 null）。
    /// 图标样式必须按它判断 —— Dock 那边拿到的是配置里的 Target，启动台如果拿 .lnk 文件名去比对，
    /// "Google Chrome.lnk" 匹配不上白底名单里的 "chrome"，同一个程序在两个地方就长得不一样。
    /// 缓存条目里是 null，<see cref="LoadIcons"/> 会在后台线程补解析一次并回填。
    /// </summary>
    public string? Target { get; set; }

    /// <summary>小写后的名称，用于"名称包含"。</summary>
    public string Lowered { get; }

    /// <summary>去掉空格标点的小写名称，用于子序列匹配（"vsc" → Visual Studio Code）。</summary>
    public string Letters { get; }

    /// <summary>拼音首字母 / 拉丁词首字母（"wx" → 微信）。</summary>
    public string Initials { get; }

    /// <summary>256 px 图标；后台线程填，填好之前是 null。</summary>
    public ImageSource? Icon { get; set; }

    /// <summary>
    /// 搜索是否命中。三条路子，任一命中即可：名称包含、名称子序列、首字母（前缀优先，也允许出现在中间，
    /// 这样 "yyy" 也能找到「网易云音乐」）。
    /// </summary>
    public bool Matches(string query)
    {
        if (query.Length == 0) return true;
        var needle = query.ToLowerInvariant();
        if (Lowered.Contains(needle, StringComparison.Ordinal)) return true;
        if (Subsequence(Letters, needle)) return true;
        return Initials.StartsWith(needle, StringComparison.Ordinal)
               || Initials.Contains(needle, StringComparison.Ordinal);
    }

    /// <summary>needle 的字符是否按顺序出现在 text 里（不必连续）。</summary>
    static bool Subsequence(string text, string needle)
    {
        int at = 0;
        foreach (char c in text)
        {
            if (at < needle.Length && c == needle[at]) at++;
            if (at == needle.Length) return true;
        }
        return false;
    }

    static string KeepLetters(string name)
    {
        var text = new System.Text.StringBuilder(name.Length);
        foreach (char c in name)
            if (char.IsLetterOrDigit(c)) text.Append(c);
        return text.ToString();
    }
}

/// <summary>
/// 启动台的内容：把用户和公共开始菜单里的 .lnk 收全、去噪、去重、按名称排序，然后在后台线程逐个解出图标。
///
/// 只收"真的是个应用"的条目：开一条快捷方式要能解析出目标，目标得是 .exe、不能是文件夹、不能是
/// 帮助/文档/安装包/许可证一类。这台机器的开始菜单有 168 条 .lnk，其中一大半是 WSL 发行版带的应用
/// （"Xfce Terminal (Ubuntu-24.04)" 这种）、卸载器、MATLAB 的激活工具和文件夹快捷方式，
/// 全塞进启动台就没法看了 —— 过滤后剩几十条真应用。
/// </summary>
internal static class LaunchpadModel
{
    public const int Columns = 7;
    public const int Rows = 4;
    public const int PageSize = Columns * Rows;

    /// <summary>名字里带这些词的条目不是应用（卸载、帮助、官网、许可证、更新器……）。</summary>
    static readonly string[] NoiseWords =
    [
        "uninstall", "卸载", "readme", "read me", "help", "帮助", "website", "官方网站", "official site",
        "repair", "修复", "documentation", "changelog", "release notes", "许可协议", "license agreement",
        // 动作型：Modify integration with ANSYS / Configure xxx / xxx Maintenance
        // 这些是"改配置"的入口，不是拿来用的应用
        "modify", "configure", "configure integration", "maintenance",
        "activate", "deactivate", "激活", "反激活", "updater", "更新程序",
        // 目标是空的 shell 项与安装型助手：解析不出 exe，只能按名字挡
        "file explorer", "control panel", "administrative tools", "run", "runonce",
        "distiller", "桌面", "此电脑", "主文件夹", "打开日志目录",
    ];

    /// <summary>目标文件是这些后缀时不是应用（帮助文档、网页、文档、安装包、系统管理单元）。</summary>
    static readonly string[] NoiseExtensions =
    [
        ".chm", ".hlp", ".txt", ".rtf", ".html", ".htm", ".url", ".pdf", ".msc", ".cpl", ".ico", ".jpg", ".png",
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
    ];

    /// <summary>
    /// 用户明确不想在启动台看到的条目：工具、组件、命令行。
    /// 这些在开始菜单里确实存在，但启动台是"点开就用"的地方，混进来只是噪音。
    /// 精确名匹配（忽略大小写），改这里就能增减。
    /// </summary>
    static readonly HashSet<string> HiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // 系统/开发工具
        "7-Zip File Manager",
        "Inno Setup Compiler",
        "Remote Simulation Manager Maintenance",
        "Register with RSM",
        "Unregister with RSM",
        "Windows App Cert Kit",
        "Windows Media Player Legacy",
        // 命令行
        "Git CMD",
        "Git GUI",
        "Git Bash",
        "Visual Studio Installer",
        "HFSS 15.0 Maintenance",
        // Office 整套都不要
        "Word",
        "Excel",
        "PowerPoint",
        "OneNote",
        "Outlook",
        "Access",
        "Publisher",
        "Node.js",
        "Office 语言首选项",
        // LibreOffice 的各模块（本体也一起，用户不要）
        "LibreOffice",
        "LibreOffice Base",
        "LibreOffice Calc",
        "LibreOffice Draw",
        "LibreOffice Impress",
        "LibreOffice Math",
        "LibreOffice Writer",
    };

    /// <summary>
    /// 多版本 / 带括号后缀的组件：IDLE (Python 3.11 64-bit)、Python 3.12 这类。
    /// 版本号会越装越多，全挡掉。
    /// </summary>
    static readonly System.Text.RegularExpressions.Regex HiddenPattern = new(
        @"^(IDLE\s*\(Python[^)]*\)|Python\s+\d+(?:\.\d+)*(?:\s+Module\s+Docs)?|LibreOffice(?:\s*[\(（].*[\)）])?)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
        System.Text.RegularExpressions.RegexOptions.Compiled);

    static bool IsHiddenName(string name) =>
        HiddenNames.Contains(name) || HiddenPattern.IsMatch(name);
    /// <summary>
    /// WSL 发行版给开始菜单塞的应用：留着只会把启动台淹掉。两种形态都要挡：
    ///   "Thunar (Ubuntu-24.04)" —— 括号后缀
    ///   "Ubuntu-24.04"          —— 发行版本身（裸名，原规则漏了）
    /// </summary>
    static readonly System.Text.RegularExpressions.Regex DistroSuffix = new(
        @"(?:\s*\((?:ubuntu|debian|kali|fedora|arch|manjaro|opensuse|alpine|almalinux|rocky)[^)]*\)\s*$)" +
        @"|^(?:ubuntu|debian|kali|fedora|manjaro|opensuse|alpine|almalinux|rocky)(?:[-\s].*)?$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>用户开始菜单在前、公共开始菜单在后：同名时用户自己那份说了算。</summary>
    static IEnumerable<string> Folders()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
    }

    // ── 扫描结果缓存 ─────────────────────────────────────────────────────
    // 上次扫出来的 (Name, Shortcut) 存成 JSON；启动台先用它秒显，后台再核对一遍。
    static string CachePath => System.IO.Path.Combine(AppPaths.Home, "launchpad-cache.json");

    sealed record CachedEntry(string Name, string Shortcut, string? Target = null);

    /// <summary>读缓存（可能为 null）。几十毫秒级，可以直接在 UI 线程调用。</summary>
    public static List<LaunchpadEntry>? LoadCached()
    {
        try
        {
            if (!System.IO.File.Exists(CachePath)) return null;
            var rows = System.Text.Json.JsonSerializer.Deserialize<List<CachedEntry>>(System.IO.File.ReadAllText(CachePath));
            if (rows is null || rows.Count == 0) return null;
            var list = new List<LaunchpadEntry>(rows.Count);
            foreach (var row in rows)
            {
                if (string.IsNullOrEmpty(row.Shortcut) || string.IsNullOrEmpty(row.Name)) continue;
                if (!StillInstalled(row.Shortcut)) continue;   // 卸载掉的程序不留
                list.Add(new LaunchpadEntry(row.Name, row.Shortcut, row.Target));
            }
            return list.Count > 0 ? LaunchpadPins.Merge(list, fast: true) : null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the Launchpad cache");
            return null;
        }
    }

    /// <summary>
    /// 缓存里的这条还在不在。这一层在 UI 线程上跑（先用缓存秒显），所以打包应用只按前缀放行、
    /// 不做 shell 查询 —— 真卸载了，后台那次重新扫描会把条目去掉。
    /// </summary>
    static bool StillInstalled(string shortcut) =>
        shortcut.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
        || shortcut.StartsWith("::", StringComparison.Ordinal)
        || System.IO.File.Exists(shortcut)
        || System.IO.Directory.Exists(shortcut);

    // 上次已把 Target/Icon 解好的条目：下次打开启动台先同步复用，首帧就有图标，后台再刷新。
    static List<LaunchpadEntry>? _warm;

    /// <summary>已带图标的条目（可能为 null）。只读使用，调用方不要修改里面的字段顺序。</summary>
    public static List<LaunchpadEntry>? LoadWarm() => _warm;

    /// <summary>应用启动后在后台预热启动台用到的表/配置/快捷方式解析，第一次打开不用在 UI 线程现算。</summary>
    public static void Prewarm()
    {
        try
        {
            PinyinIndex.Warmup();
            var cached = LoadCached();
            // 顺便把缓存条目的 Target 和图标都预先解好（Icons 内存/磁盘缓存命中时很快），
            // 第一次点开启动台也能直接拿到带图标的条目。
            if (cached is { Count: > 0 }) LoadIcons(cached, _ => { }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Prewarming the Launchpad");
        }
    }

    /// <summary>把扫描结果写回缓存（后台线程调用）。手动加入启动台的条目存在配置里，不写进缓存。</summary>
    public static void SaveCache(IReadOnlyList<LaunchpadEntry> entries)
    {
        try
        {
            var rows = entries.Where(e => !e.IsCustom).Select(e => new CachedEntry(e.Name, e.Shortcut, e.Target)).ToList();
            var json = System.Text.Json.JsonSerializer.Serialize(rows);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CachePath)!);
            System.IO.File.WriteAllText(CachePath, json);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Writing the Launchpad cache");
        }
    }

    public static List<LaunchpadEntry> Scan()
    {
        var byTarget = new Dictionary<string, LaunchpadEntry>(StringComparer.OrdinalIgnoreCase);
        int considered = 0, skippedDistro = 0, skippedNoise = 0, skippedNotApp = 0, skippedSystem = 0, merged = 0, skippedHidden = 0;
        using var targets = new ShortcutTargets();

        foreach (var root in Folders())
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            foreach (var file in Shortcuts(root))
            {
                if (IsInStartup(file, root)) continue;
                var name = Clean(System.IO.Path.GetFileNameWithoutExtension(file));
                if (name.Length == 0) continue;
                considered++;

                if (DistroSuffix.IsMatch(name)) { skippedDistro++; continue; }
                if (IsNoise(name)) { skippedNoise++; continue; }
                if (IsHiddenName(name)) { skippedHidden++; continue; }

                var target = targets.Target(file);
                if (!IsApplication(target) || !TargetProbe.Exists(file)) { skippedNotApp++; continue; }
                if (IsSystemTool(target)) { skippedSystem++; continue; }

                // 同一个程序在开始菜单里常有好几条（微信两份、Gmail 走 chrome_proxy……）：按目标合并。
                // 解析不出目标（UWP 的 shell: 条目）时用快捷方式路径当键，别把条目丢掉。
                var key = string.IsNullOrWhiteSpace(target) ? "lnk:" + file : target;
                if (byTarget.TryGetValue(key, out var existing))
                {
                    merged++;
                    // 名字取更短的那条："微信" 胜过 "微信 (64-bit)"。
                    if (name.Length < existing.Name.Length) byTarget[key] = new LaunchpadEntry(name, file, target);
                    continue;
                }
                byTarget[key] = new LaunchpadEntry(name, file, target);
            }
        }

        // 打包应用（Store / MSIX：ChatGPT、Windows Terminal、设置……）在开始菜单目录里没有 .lnk，
        // 只能从 shell:AppsFolder 枚举。和开始菜单里的条目可能重名（Edge 两处都有），按名字去重，
        // 开始菜单那份先到先得（它有 .lnk，能"在资源管理器中显示"）。
        var taken = new HashSet<string>(byTarget.Values.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        int packaged = 0, skippedPackaged = 0;
        foreach (var (name, aumid) in ShellItems.AppsFolderApps())
        {
            var clean = Clean(name);
            if (clean.Length == 0 || IsNoise(clean) || IsHiddenName(clean) || DistroSuffix.IsMatch(clean)
                || IsPackagedWrapper(aumid) || !taken.Add(clean))
            {
                skippedPackaged++;
                continue;
            }
            var target = ShellItems.AppsFolder + aumid;
            byTarget["aumid:" + aumid] = new LaunchpadEntry(clean, target, target);
            packaged++;
        }

        // Some installed desktop apps/games never create a Start-menu shortcut (for example
        // 「燕云十六声」 keeps only its launcher .lnk in E:\yysls). Their uninstall registration still
        // carries a proper display name and DisplayIcon executable, so use that as a fallback.
        var knownTargets = new HashSet<string>(
            byTarget.Values.Select(e => e.Target).Where(t => !string.IsNullOrWhiteSpace(t))!,
            StringComparer.OrdinalIgnoreCase);
        int registered = 0, skippedRegistered = 0;
        foreach (var (rawName, rawPath) in RegisteredApps())
        {
            string clean = Clean(rawName);
            string? exe = RegisteredIconExecutable(rawPath);
            if (clean.Length == 0 || exe is null || IsNoise(clean) || IsHiddenName(clean)
                || DistroSuffix.IsMatch(clean) || RegisteredNoise.IsMatch(clean)
                || RegisteredNoise.IsMatch(exe) || !IsApplication(exe) || IsSystemTool(exe)
                || knownTargets.Contains(exe) || !taken.Add(clean))
            {
                skippedRegistered++;
                continue;
            }
            knownTargets.Add(exe);
            byTarget["registered:" + exe] = new LaunchpadEntry(clean, exe, exe);
            registered++;
        }

        var entries = byTarget.Values.ToList();
        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        LaunchpadPins.PruneUnavailable();
        var mergedEntries = LaunchpadPins.Merge(entries);
        Log.Info($"Launchpad: {mergedEntries.Count} apps kept of {considered} shortcuts " +
                 $"(distro {skippedDistro}, noise {skippedNoise}, not-an-app {skippedNotApp}, " +
                  $"system {skippedSystem}, hidden {skippedHidden}, merged {merged}, " +
                  $"packaged {packaged} added / {skippedPackaged} skipped, " +
                  $"registered {registered} added / {skippedRegistered} skipped, " +
                  $"pinned {mergedEntries.Count - entries.Count})");
        return mergedEntries;
    }

    static readonly System.Text.RegularExpressions.Regex RegisteredNoise = new(
        @"redistributable|shared framework|\.net (sdk|runtime)|windows desktop runtime|windows software development kit|" +
        @"windows sdk|maintenance service|visual studio installer|office clicktorun|webview2 runtime|package cache|" +
        @"anticheat|anti-cheat|easy anti-cheat|battleye|\bpython \d|\bsoftware development kit\b|" +
        @"clicktorun|remote simulation manager|rsmservice|software protection platform",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Installed programs registered for uninstall, across 64/32-bit HKLM and HKCU.</summary>
    static IEnumerable<(string Name, string DisplayIcon)> RegisteredApps()
    {
        var roots = new (Microsoft.Win32.RegistryKey Root, string Path)[]
        {
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Microsoft.Win32.Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (root, path) in roots)
        {
            using var parent = root.OpenSubKey(path);
            if (parent is null) continue;
            foreach (string subName in parent.GetSubKeyNames())
            {
                string? name = null, icon = null;
                try
                {
                    using var sub = parent.OpenSubKey(subName);
                    if (sub is null) continue;
                    if (sub.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (sub.GetValue("ParentKeyName") is string pk && pk.Length > 0) continue;
                    name = sub.GetValue("DisplayName") as string;
                    icon = sub.GetValue("DisplayIcon") as string;
                }
                catch { /* inaccessible/broken uninstall record: just ignore it */ }
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(icon))
                    yield return (name!, icon!);
            }
        }
    }

    /// <summary>Parse DisplayIcon ("path",0 / path,-123 / plain path) into an existing absolute .exe path.</summary>
    static string? RegisteredIconExecutable(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = raw.Trim();
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            if (end < 0) return null;
            text = text[1..end];
        }
        else
        {
            int comma = text.LastIndexOf(',');
            if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out _)) text = text[..comma];
        }
        try
        {
            text = Environment.ExpandEnvironmentVariables(text.Trim());
            if (!System.IO.Path.IsPathFullyQualified(text)) return null;
            string full = System.IO.Path.GetFullPath(text);
            return full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(full) ? full : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 目标是否"是个应用"：必须解析得出来、是文件、不是文件夹、不是文档/安装包一类。
    /// 解析不出来（坏快捷方式、UWP 的 shell: 目标）时按名字放行 —— 宁可多留一条也不要漏掉真应用。
    /// </summary>
    static bool IsApplication(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return true;
        try
        {
            if (Directory.Exists(target)) return false;
            var extension = System.IO.Path.GetExtension(target);
            if (extension.Length > 0 && NoiseExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return false;
            // 安装器的图标壳（Windows\Installer\{GUID}\foo.ico）不是应用
            if (target.Contains(@"\Windows\Installer\", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Checking the shortcut target {target}");
            return true;
        }
    }

    /// <summary>系统自带工具的文件名：它们也出现在开始菜单里，但不是"应用"。</summary>
    static readonly string[] SystemTools =
    [
        "explorer.exe",            // "打开日志目录"/"桌面" 这类快捷方式其实都是它
        "cmd.exe", "control.exe", "charmap.exe", "dfrgui.exe", "cleanmgr.exe", "regedit.exe",
        "taskmgr.exe", "perfmon.exe", "msinfo32.exe", "msconfig.exe", "iscsicpl.exe", "mdsched.exe",
        "odbcad32.exe", "recoverydrive.exe", "narrator.exe", "magnify.exe", "osk.exe",
        "voiceaccess.exe", "livecaptions.exe", "psr.exe", "wslg.exe", "systemsettings.exe",
        "mmc.exe", "eventvwr.exe", "resmon.exe",
    ];

    /// <summary>
    /// 目标是不是 Windows 自带的工具：%WINDIR% 下的东西几乎都是（命令提示符、控制面板、磁盘整理、
    /// 事件查看器、辅助功能…），真应用不会装在那里；再加上一份文件名名单兜住 Program Files 里的系统件。
    /// </summary>
    static bool IsSystemTool(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;      // 未知目标：按应用放行
        var file = System.IO.Path.GetFileName(target);
        if (file.Length > 0 && SystemTools.Contains(file, StringComparer.OrdinalIgnoreCase)) return true;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrEmpty(windows) && target.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// shell:AppsFolder 里混着大量经典快捷方式的包装，它们不是打包应用，也不该进启动台：
    ///   · <c>Microsoft.AutoGenerated.{GUID}</c> —— 任务管理器、计算机管理、各种命令行、卸载器；
    ///   · 网址（"哔哩哔哩官网"、"Git FAQs"）、<c>::{CLSID}</c> 命名空间项（此电脑、主文件夹）；
    ///   · 带路径形态的（<c>{KNOWNFOLDERID}\cmd.exe</c>、<c>D:\matlab\bin\…\x.exe</c>、文件夹）——
    ///     这些在开始菜单那边已经按同一套规则筛过，从这里再进来一遍只是重复的噪音；
    ///   · 剩下几个无路径的系统入口，单独列在 <see cref="PackagedNoiseAumids"/>。
    /// 真打包应用的 AUMID 形如 <c>PackageFamilyName!AppId</c>，不含任何分隔符。
    /// </summary>
    static bool IsPackagedWrapper(string aumid) =>
        aumid.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase)
        || aumid.Contains("://", StringComparison.Ordinal)
        || aumid.StartsWith("::", StringComparison.Ordinal)
        || aumid.Contains('\\')
        || aumid.Contains('/')
        || PackagedNoiseAumids.Contains(aumid);

    /// <summary>没有路径、但确实是系统管理入口的 AUMID（控制面板、运行、远程桌面、Windows 工具）。</summary>
    static readonly HashSet<string> PackagedNoiseAumids = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Windows.ControlPanel",
        "Microsoft.Windows.Shell.RunDialog",
        "Microsoft.Windows.RemoteDesktop",
        "Microsoft.Windows.AdministrativeTools",
    };

    /// <summary>
    /// 自己逐层走目录。开始菜单里真有读不了的文件夹（这台机器上就有一个 "程序"），而
    /// <c>EnumerateFiles(AllDirectories)</c> 碰到一个就整体抛异常，会把后面所有快捷方式一起丢掉；
    /// 这里坏一个文件夹只记一条日志，接着走其余的。
    /// </summary>
    /// <summary>已经记过日志的"拒绝访问"目录（系统目录，一次就够）。</summary>
    static readonly HashSet<string> _deniedLogged = new(StringComparer.OrdinalIgnoreCase);

    static IEnumerable<string> Shortcuts(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            string[] files, folders;
            try
            {
                // Windows 在开始菜单里放了一批"旧式本地化"目录（如 "程序"），它们是 Hidden+System 的
                // ReparsePoint，枚举一律被拒；跳过去既不丢应用（内容在 Programs 里），也省掉每次扫描的异常。
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;

                files = Directory.GetFiles(folder, "*.lnk");
                folders = Directory.GetDirectories(folder);
            }
            catch (UnauthorizedAccessException)
            {
                // 只记一次：这是系统目录的固定行为，不是故障
                if (_deniedLogged.Add(folder)) Log.Info($"Start menu folder skipped (access denied): {folder}");
                continue;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Reading the Start menu at {folder}");
                continue;
            }
            foreach (var file in files) yield return file;
            foreach (var sub in folders) pending.Push(sub);
        }
    }

    /// <summary>启动台图标的解码边长（DIU 96 下 1:1，和启动台的 IconSize 96 对应）。</summary>
    public const int IconSize = 128;

    /// <summary>
    /// 解出所有图标，每解一个回调一次（界面先把名字摆上去，图标慢慢填）。
    ///
    /// 实测的坑：83 个图标串行要 **19 秒**才填完（每条一次 shell COM + 一次 128px 重绘），
    /// 用户看到的就是"打开启动台半天不出图"。现在分三步：
    ///   1. 串行先解析 .lnk 的目标（WScript.Shell 晚绑定不适合多线程共用，而且这步很快）；
    ///   2. 六路并发解图标（<see cref="Icons"/> 命中内存/磁盘缓存时几乎是零成本）；
    ///   3. 每解出一个就回调，界面不必等全部完成。
    /// </summary>
    public static void LoadIcons(IReadOnlyList<LaunchpadEntry> entries, Action<LaunchpadEntry> loaded, CancellationToken token)
    {
        // 缓存里读出来的条目没有 Target，这里现解析一条 —— 否则 hint 会退化成 .lnk 文件名，
        // 白底名单（chrome / msedge / code …）全匹配不上，启动台和 Dock 就会长得不一样。
        using (var targets = new ShortcutTargets())
        {
            foreach (var entry in entries)
            {
                if (token.IsCancellationRequested) return;
                if (entry.IsWebApp || !string.IsNullOrEmpty(entry.Target)) continue;
                try
                {
                    entry.Target = entry.IsShellItem ? entry.Shortcut : targets.Target(entry.Shortcut);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"Resolving the target of {entry.Shortcut}");
                }
            }
        }

        // 配置读一次：每条图标要按它的图标设置加工（应用设置 / 固定项的旧字段 / 自定义图标文件）。
        var config = DockConfig.LoadOrCreate();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = token };
        try
        {
            Parallel.ForEach(entries, options, entry =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    entry.Icon = AdjustIcon(entry, config);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"Launchpad icon of {entry.Shortcut}");
                }
                loaded(entry);
            });
        }
        catch (OperationCanceledException)
        {
            return;
        }
        // 全部解完才替换 warm 快照（取消/半途退出不会覆盖上一次完整的带图标条目）。
        if (!token.IsCancellationRequested)
            _warm = entries as List<LaunchpadEntry> ?? entries.ToList();
        Log.Info($"Launchpad: icons loaded for {entries.Count} apps");
    }

    /// <summary>
    /// 重新解这一条的图标：启动台里刚改过它的图标设置，要立刻重画，而不是等下次打开启动台。
    /// </summary>
    public static void ReloadIcon(LaunchpadEntry entry)
    {
        try
        {
            if (!entry.IsWebApp && string.IsNullOrEmpty(entry.Target) && !entry.IsShellItem)
            {
                using var shortcuts = new ShortcutTargets();
                entry.Target = shortcuts.Target(entry.Shortcut);
            }
            // 换过样式/图标文件：只丢掉这一条的缓存，别把另外 80 多个图标一起作废
            Icons.Forget(entry.Shortcut);
            entry.Icon = AdjustIcon(entry, DockConfig.LoadOrCreate());
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Reloading the icon of {entry.Name}");
        }
    }

    /// <summary>
    /// 一条应用最终显示的图标：自定义图标文件优先，样式取
    /// <see cref="DockConfig.AppOverrides"/>（启动台里设的）→ 固定项自己的 → 默认规则。
    /// 两个地方显示同一个应用，长得一样才不奇怪；启动台只读配置，不动 Dock 的固定项。
    /// </summary>
    /// <remarks>只读 <paramref name="entry"/> 已解析好的 Target，不碰 COM —— 会在多线程里被并发调用。</remarks>
    internal static ImageSource? AdjustIcon(LaunchpadEntry entry, DockConfig config)
    {
        if (entry.IsWebApp)
        {
            string url = entry.WebUrl!;
            string path = !string.IsNullOrWhiteSpace(entry.IconPath) ? entry.IconPath! : WebApps.IconPathFor(url);
            if (!System.IO.File.Exists(path)) path = WebApps.EnsureIcon(entry.Name, url);
            if (!string.IsNullOrWhiteSpace(path) && Icons.FromFile(path, "raw", IconSize) is { } webIcon) return webIcon;
            return Icons.FromFile(path, null, IconSize);
        }
        // 打包应用的 Shortcut 本身就是解析名，就是它自己的"目标"；只有 .lnk 才需要解一次。
        if (string.IsNullOrEmpty(entry.Target))
            entry.Target = entry.IsShellItem ? entry.Shortcut : null;
        var pinned = PinnedEntries.Find(config, entry.Shortcut);
        var icon = config.AppOverrideFor(entry.Shortcut);
        var style = icon?.IconStyle ?? pinned?.IconStyle;
        var iconPath = icon?.IconPath ?? pinned?.IconPath;
        if (!string.IsNullOrWhiteSpace(iconPath) && Icons.FromFile(iconPath, style, IconSize) is { } custom)
            return custom;
        // 走 Icons 的三层缓存（内存 / 磁盘 / 现解）；hint 用解析出来的目标，白底名单才匹配得上。
        // 打包/AppsFolder 条目如果和某个固定项是同一个应用（如 FilmCraft 的 shell 条目 vs 固定 exe），
        // 用固定项的 exe 目标取图：和 Dock 完全同一份源图，不会一边 exe 资源图标、一边 AppsFolder 图标。
        string target = entry.Shortcut;
        if (entry.IsShellItem && pinned is not null && pinned.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(pinned.Target, entry.Shortcut, StringComparison.OrdinalIgnoreCase))
            target = pinned.Target;
        return Icons.For(target, style, IconSize, entry.Target ?? entry.Shortcut);
    }

    /// <summary>启动：交给 Launcher（它负责 shell: 路径、出错记日志），和 Dock 上的图标走同一条路。</summary>
    public static void Launch(LaunchpadEntry entry, System.IntPtr owner = default)
    {
        if (string.IsNullOrEmpty(entry.Shortcut)) return;
        try
        {
            if (entry.IsWebApp)
            {
                WebApps.Open(entry.WebUrl!);
                return;
            }
            // 带上应用设置：「以管理员身份运行」在启动台里点也要生效（那是应用属性，不是 Dock 固定项的）
            var app = DockConfig.LoadOrCreate();
            var config = new DockItemConfig { Name = entry.Name, Target = entry.Shortcut };
            Launcher.Launch(new DockItem(config, app.AppOverrideFor(entry.Shortcut)), owner);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Launching {entry.Shortcut}");
        }
    }

    /// <summary>在文件资源管理器中选中那条快捷方式（打包应用没有文件，退化成打开应用列表）。</summary>
    public static void Reveal(LaunchpadEntry entry)
    {
        try
        {
            if (entry.IsShellItem)
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("explorer.exe", ShellItems.AppsFolder.TrimEnd('\\')) { UseShellExecute = true })?.Dispose();
                return;
            }
            var file = Environment.ExpandEnvironmentVariables(entry.Shortcut);
            var argument = File.Exists(file) ? $"/select,\"{file}\"" : $"\"{file}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", argument) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Showing {entry.Shortcut} in Explorer");
        }
    }

    static bool IsInStartup(string file, string root)
    {
        var relative = System.IO.Path.GetRelativePath(root, file);
        var folder = System.IO.Path.GetDirectoryName(relative);
        if (folder is null) return false;
        return folder.Contains("Startup", StringComparison.OrdinalIgnoreCase) || folder.Contains("启动", StringComparison.Ordinal);
    }

    /// <summary>去掉开始菜单里那些"给人看但占地方"的尾巴：位数、" - 快捷方式"、安装包后缀。</summary>
    static string Clean(string name)
    {
        var text = name.Trim();
        foreach (var suffix in new[] { " (64-bit)", " (32-bit)", " - Shortcut", " - 快捷方式", " (快捷方式)" })
        {
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) text = text[..^suffix.Length].Trim();
        }
        return text;
    }

    /// <summary>拉丁词按整词比（"helper" 不该被 "help" 误杀），中文词直接包含比。</summary>
    static bool IsNoise(string name)
    {
        var lower = name.ToLowerInvariant();
        foreach (var word in NoiseWords)
        {
            if (word.Length == 0) continue;
            if (word[0] < 0x80)
            {
                if (lower == word) return true;
                if (lower.StartsWith(word, StringComparison.Ordinal) && !char.IsLetter(lower[word.Length])) return true;
                if (lower.StartsWith(word + " ", StringComparison.Ordinal) || lower.Contains(" " + word, StringComparison.Ordinal)) return true;
            }
            else if (lower.Contains(word, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 解快捷方式的目标路径。用一次 WScript.Shell 的后期绑定调用，比每条都起一个 COM 对象快得多；
    /// 失败就返回 null（调用方按"未知目标"处理，不会因为一条坏链接丢掉整份清单）。
    /// 预览工具（--icon-preview）也用它，保证调图标时看到的就是启动台里那一条。
    /// </summary>
    internal sealed class ShortcutTargets : IDisposable
    {
        readonly object? _shell;

        public ShortcutTargets()
        {
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type is not null) _shell = Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Creating the shortcut reader");
            }
        }

        public string? Target(string shortcut)
        {
            if (_shell is null) return null;
            try
            {
                var link = _shell.GetType().InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, _shell, [shortcut]);
                if (link is null) return null;
                var target = link.GetType().InvokeMember("TargetPath",
                    System.Reflection.BindingFlags.GetProperty, null, link, null) as string;
                return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Reading the shortcut {shortcut}");
                return null;
            }
        }

        public void Dispose()
        {
            if (_shell is not null && Marshal.IsComObject(_shell)) Marshal.FinalReleaseComObject(_shell);
        }
    }
}

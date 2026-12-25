using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// The commands the installer, the uninstaller and the CI use. None of them opens a window, so they are safe to run
/// while the dock is (or is not) running.
/// </summary>
internal static class CommandLine
{
    /// <summary>Message the running dock answers by quitting normally (app bar and hooks released).</summary>
    public const string QuitMessageName = "MacDock.Quit";
    /// <summary>Broadcast after the config changed on disk so a running dock can pick it up.</summary>
    public const string ReloadMessageName = "MacDock.ReloadConfig";

    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int processId);

    /// <summary>Handles <paramref name="args"/> if it is one of these commands; null when the dock should start instead.</summary>
    public static int? Run(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "--quit":
                Quit();
                return 0;
            case "--restore-taskbar":
            case "--restore-taskbar-if-orphaned":
            case "--hide-taskbar":
                // Compatibility with uninstall data written by old taskbar-replacement builds. Those
                // uninstallers may call back into the current exe with these removed flags. Never fall
                // through to RunDock here: launching the Dock would make Inno wait forever.
                return 0;
            case "--uninstall":
                // Closes the dock and removes its start-up entries; the native taskbar is never touched.
                Quit();
                AutoStart.Set(false);
                return 0;
            case "--add-to-dock":
                return AddToDock(args.Skip(1));
            case "--add-to-launchpad":
                return AddToLaunchpad(args.Skip(1));
            case "--add-web-app":
                return AddWebAppCommand(args.Skip(1).ToList());
            case "--set-autostart":
                return SetAutostart(args.ElementAtOrDefault(1));
            case "--selftest":
                return SelfTest();
            case "--toast-test":
                // 排查"勿扰切换不弹通知"用：走与运行时完全相同的发送路径，弹一条并等它显示完。
                // 不模拟鼠标键盘，也不碰 Dock 状态。命令行进程没有初始化过语言，先按配置跟上。
                Loc.Init(DockConfig.LoadOrCreate().Settings.Language);
                DndNotifier.EnsureRegistered();
                // 必须等子进程：脚本里 WinRT 调用失败时退出码非 0，不等就会误报 "ok"。
                bool sent = DndNotifier.Show(Loc.T("Game Mode"), Loc.T("On · {0}", Loc.T("turned on by hand")), waitMs: 8000);
                Print($"toast sent: {(sent ? "ok" : DndNotifier.LastError ?? "failed")}");
                return sent ? 0 : 1;
            case "--icon-preview":
                // 调图标观感用：把原图和加工后的图标渲染成 PNG，不用开外壳（见 Core/IconPreview.cs）
                return IconPreview.Run(args.Skip(1).ToList());
            case "--export-icon-library":
                // 调 IconArt / 默认图标样式后重新导出内置图标库（见 Core/IconLibrary.cs）
                return IconLibrary.Export(args.ElementAtOrDefault(1) ?? Path.Combine(Path.GetTempPath(), "MacDock-icon-library")) == 0 ? 0 : 1;
            case "--pin-new-file":
                return PinNewFile();
            case "--version":
                Print(Version);
                return 0;
            default:
                return null;
        }
    }

    /// <summary>Optional installer task: best-effort Pin to Start, with a manual fallback when Windows refuses.</summary>
    static int PinNewFile()
    {
        bool ok = StartMenuPin.TryPinNewFile(out string detail);
        Log.Info("Start menu pin: " + (ok ? "ok" : "not completed") + " - " + detail);
        if (!ok)
        {
            System.Windows.MessageBox.Show(
                "Windows 11 不允许安装程序静默固定第三方磁贴，本次自动固定未完成。\n\n" +
                "请打开开始菜单，搜索“新建文件”，右键它并选择“固定到开始屏幕”。\n只需手动确认一次。\n\n" +
                "详情：" + detail,
                "MacDock 新建文件", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        return ok ? 0 : 1;
    }

    public static string Version => AppInfo.Version;

    /// <summary>
    /// 诊断入口：启动完成后在固定位置弹一个样例菜单，只用于截图验收外观。
    /// 它不退出进程，所以不像其它命令那样在 <see cref="Run"/> 里分流，而是由 DockWindow 启动后读取。
    /// </summary>
    public static bool PreviewMenu => Environment.GetCommandLineArgs().Contains("--menu");

    /// <summary>诊断入口：启动完成后直接打开设置窗口，只用于截图验收界面。</summary>
    public static bool PreviewSettings => Environment.GetCommandLineArgs().Contains("--settings-preview");

    /// <summary>诊断入口：启动完成后打开「添加应用到启动台」对话框。</summary>
    public static bool PreviewAdd => Environment.GetCommandLineArgs().Contains("--add-preview");


    /// <summary>
    /// Appends the given files/shortcuts to the pinned list and tells the running dock to reload.
    /// Used by the Explorer context-menu entry ("添加到拓展坞").
    /// </summary>
    /// <summary>把路径加进 Dock 固定项并广播重载。启动台的右键菜单也走这里。</summary>
    public static int AddToDock(IEnumerable<string> paths)
    {
        // 打包应用（Store / MSIX）给进来的是裸 AUMID 或 WindowsApps 里的 exe，统一换成
        // shell:AppsFolder\<AUMID>；只有 shell 认得的解析名才启动得起来（直接跑包内 exe 会失败）。
        var targets = paths
            .Select(ShellItems.NormalizeAppTarget)
            .Where(ShellItems.IsAppTarget)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (targets.Count == 0) return 2;

        int added = PinnedEntries.Pin(targets);
        if (added < 0)
        {
            Print("failed to save the dock configuration");
            return 3;
        }
        if (added == 0) return 0;   // 已经在里面：不算失败，只是没事可做

        Print($"added {added} item(s) to the dock");
        return 0;
    }

    /// <summary>
    /// Explorer 右键「添加到启动台」：把文件/快捷方式加入启动台（写配置并广播重载）。
    /// 启动台里已经有的（开始菜单扫描出来的、打包应用、或之前手动加过的）直接跳过，不重复添加。
    /// </summary>
    public static int AddToLaunchpad(IEnumerable<string> paths)
    {
        int added = LaunchpadPins.Pin(paths, out int existing);
        if (added == -2) return 2;   // 没有有效目标
        if (added < 0) return 3;     // 配置保存失败：磁盘上的旧配置不动
        if (added > 0) Print($"added {added} item(s) to the launchpad");
        else if (existing > 0) Print("already in the launchpad");
        return 0;
    }

    /// <summary>解析 --add-web-app 的参数（纯函数，可单测）。</summary>
    internal static bool TryParseAddWebAppArgs(IReadOnlyList<string> args, out string url, out string name, out string icon, out string browser, out string error)
    {
        url = name = icon = browser = "";
        error = "";
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a is "--name" or "--icon" or "--browser")
            {
                if (i + 1 >= args.Count) { error = $"missing value for {a}"; return false; }
                string v = args[++i];
                if (a == "--name") name = v;
                else if (a == "--icon") icon = v;
                else browser = v;
            }
            else if (a.StartsWith("--", StringComparison.Ordinal))
            {
                error = "unknown option: " + a;
                return false;
            }
            else if (url.Length == 0)
            {
                url = a;
            }
            else
            {
                error = "unexpected extra argument: " + a;
                return false;
            }
        }
        if (string.IsNullOrWhiteSpace(url)) { error = "missing url"; return false; }
        return true;
    }

    /// <summary>
    /// 命令行添加网页应用到程序坞（供 tools/add-webapp.ps1 包装调用）：
    /// 走 <see cref="DockConfig.TryUpdate"/> 跨进程锁内原子写并广播热重载，不再由脚本直接改写 config.json。
    /// 默认（--browser auto）写现代 Url 字段；显式指定浏览器时写旧版 Target=浏览器 + Arguments="--app=URL" 格式以保留选浏览器行为。
    /// </summary>
    static int AddWebAppCommand(IReadOnlyList<string> args)
    {
        if (!TryParseAddWebAppArgs(args, out string rawUrl, out string name, out string icon, out string browser, out string error))
        {
            Print("add-web-app: " + error);
            return 2;
        }
        if (!WebApps.TryNormalizeUrl(rawUrl, out string normalized))
        {
            Print("add-web-app: invalid url: " + rawUrl);
            return 2;
        }
        string display = !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : normalized);

        string? iconPath = null;
        if (!string.IsNullOrWhiteSpace(icon))
        {
            string expanded;
            try { expanded = Path.GetFullPath(Environment.ExpandEnvironmentVariables(icon.Trim().Trim('"'))); }
            catch
            {
                Print("add-web-app: invalid icon path: " + icon);
                return 2;
            }
            if (!File.Exists(expanded))
            {
                Print("add-web-app: icon file not found: " + expanded);
                return 2;
            }
            iconPath = expanded;
        }

        string browserPref = (browser ?? "").Trim();
        bool explicitBrowser = browserPref.Length > 0 && !browserPref.Equals("auto", StringComparison.OrdinalIgnoreCase);
        string? browserExe = null;
        if (explicitBrowser)
        {
            browserExe = WebApps.FindBrowserByName(browserPref);
            if (browserExe is null)
            {
                Print("add-web-app: browser not found: " + browserPref);
                return 2;
            }
        }

        bool already = false;
        bool added = false;
        bool ok = DockConfig.TryUpdate(config =>
        {
            if (config.Items.Any(i => WebApps.SameUrl(WebApps.UrlOf(i), normalized)))
            {
                already = true;
                return false;
            }
            if (explicitBrowser && browserExe is not null)
            {
                config.Items.Add(new DockItemConfig
                {
                    Name = display,
                    Target = browserExe,
                    Arguments = $"--app=\"{normalized}\"",
                    IconPath = iconPath,
                    IconStyle = iconPath is null ? null : "raw",
                });
            }
            else
            {
                config.Items.Add(new DockItemConfig
                {
                    Name = display,
                    Target = normalized,
                    Url = normalized,
                    IconPath = iconPath,
                    IconStyle = iconPath is null ? null : "raw",
                });
            }
            added = true;
            return true;
        }, TimeSpan.FromSeconds(5));

        if (!ok)
        {
            Print("add-web-app: failed to save the dock configuration");
            return 3;
        }
        if (already)
        {
            Print("add-web-app: already pinned: " + normalized);
            return 0;
        }
        if (added)
        {
            Log.Info($"Web app added via CLI: {display} -> {normalized}");
            RequestReload();
            Print($"added web app: {display} -> {normalized}");
        }
        return 0;
    }

    /// <summary>写完配置后让运行中的 Dock 重读（配置也可能是 <c>--launchpad</c> 那个进程写的）。</summary>
    internal static void RequestReload() => Broadcast(ReloadMessageName);

    /// <summary>Post a registered message to the dock window so it reloads the config from disk.</summary>
    static void Broadcast(string messageName)
    {
        uint msg = RegisterWindowMessage(messageName);
        if (msg == 0) return;
        var hwnd = FindWindow(null, AppInfo.Name);
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, (int)msg, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>
    /// Asks a running dock to quit and waits for it to be gone.
    /// 只认拥有标题为 MacDock 的顶层窗口的进程（Dock 主窗口）：--new-file / --launchpad 等
    /// 辅助进程不会被误杀；没有 Dock 窗口就什么都不做。
    /// </summary>
    static void Quit()
    {
        var docks = new Dictionary<uint, IntPtr>();
        EnumWindows((h, _) =>
        {
            int len = GetWindowTextLength(h);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            _ = GetWindowText(h, sb, sb.Capacity);
            if (!string.Equals(sb.ToString(), AppInfo.Name, StringComparison.Ordinal)) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid != 0 && pid != (uint)Environment.ProcessId && !docks.ContainsKey(pid)) docks[pid] = h;
            return true;
        }, IntPtr.Zero);
        if (docks.Count == 0) return;

        int msg = (int)RegisterWindowMessage(QuitMessageName);
        foreach (var hwnd in docks.Values) PostMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);

        var running = new List<Process>();
        foreach (uint pid in docks.Keys)
        {
            try { running.Add(Process.GetProcessById((int)pid)); } catch (Exception) { }
        }
        long deadline = Environment.TickCount64 + 8000;
        bool allGone = true;
        foreach (var p in running)
        {
            int remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
            if (!WaitQuietly(p, remaining)) allGone = false;
        }
        if (!allGone)
        {
            // Did not answer: stop it. 进程可能在等待期间刚好自己退出，Kill 要吞掉异常。
            foreach (var p in running)
            {
                try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
            }
        }
        foreach (var p in running) p.Dispose();
    }

    static bool WaitQuietly(Process p, int ms)
    {
        try { return p.WaitForExit(ms); } catch (Exception) { return true; }
    }

    static int SetAutostart(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        if (v == "keep")
        {
            // 静默更新：保留用户当前的「开机时自动启动」设置，只把自启路径对账到刚安装的新 exe。
            AutoStart.Set(DockConfig.LoadOrCreate().Settings.StartWithWindows);
            return 0;
        }
        bool? on = v switch
        {
            "on" or "1" or "true" => true,
            "off" or "0" or "false" => false,
            _ => null,
        };
        if (on is null)
        {
            // 漏参/拼错不能当成“关”：那会静默删掉用户的自启。
            Print("usage: --set-autostart on|off|keep");
            return 2;
        }
        if (!DockConfig.TryUpdate(config => { config.Settings.StartWithWindows = on.Value; return true; }))
            return 3;
        AutoStart.Set(on.Value);
        return 0;
    }

    /// <summary>
    /// A quick check for the CI and for users who report a problem: the parts that need no window, each on its own line.
    /// Exit code 0 when everything passed.
    /// </summary>
    static int SelfTest()
    {
        int failures = 0;
        void Check(string name, Func<string> test)
        {
            try
            {
                Print($"ok    {name}: {test()}");
            }
            catch (Exception ex)
            {
                failures++;
                Print($"FAIL  {name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        Print($"{AppInfo.Name} {Version} self-test");
        Check("displays", () =>
        {
            var all = Displays.All();
            if (all.Count == 0) throw new InvalidOperationException("no display");
            return string.Join(", ", all.Select(d => $"{d.DeviceName} {d.Bounds.Width}x{d.Bounds.Height} @{d.Scale:0.##}"));
        });
        Check("language", () =>
        {
            Loc.Init("en");
            string en = Loc.T("Quit {0}", AppInfo.Name);
            Loc.Init("it");
            string it = Loc.T("Quit {0}", AppInfo.Name);
            Loc.Init("zh-CN");
            string zh = Loc.T("Quit {0}", AppInfo.Name);
            if (it == en) throw new InvalidOperationException("Italian table not used");
            if (zh == en) throw new InvalidOperationException("Chinese table not used");
            if (zh == it) throw new InvalidOperationException("the Chinese table is the Italian one");
            var problems = Loc.ChineseTableProblems(); // 中文表漏 key 或丢了 {n} 占位符
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
            // 下拉项由 Loc.Languages 生成：显示名重复说明有语言没配名字，选中项会错位。
            var names = Loc.Languages.Select(Loc.LanguageName).ToList();
            if (names.Distinct().Count() != names.Count) throw new InvalidOperationException("duplicate language names: " + string.Join(", ", names));
            // "" = 跟随 Windows：中文 Windows 上默认就该是中文，不然默认语言选错了。
            Loc.Init("");
            if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" && Loc.T("Quit {0}", AppInfo.Name) != zh)
                throw new InvalidOperationException("\"\" does not follow the Chinese Windows UI language");
            return $"{en} / {it} / {zh}";
        });
        Check("layout", () =>
        {
            var m = new DockMetrics(48, 80);
            var layout = new DockLayout();
            var slots = Enumerable.Repeat(new DockSlot(true, 1), 10).ToList();
            layout.Compute(m, slots, 1920, 960, 1);
            if (layout.PlateStart < 0 || layout.PlateEnd > 1920) throw new InvalidOperationException("plate off screen");
            return $"plate {layout.PlateStart:0}..{layout.PlateEnd:0}";
        });
        Check("shell icons", () =>
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return ShellItems.Icon(explorer) is { } icon ? $"{icon.Width}x{icon.Height}" : throw new InvalidOperationException("no icon");
        });
        Check("taskbar", () => TaskbarState.FindExplorerTray() != IntPtr.Zero ? "Explorer taskbar found" : "no Explorer taskbar (service session)");
        // 用户报"无窗口桌面上 Dock 不能常驻"时，先看这一行：桌面判定 + 是谁挡着（2026-12-13）
        Check("desktop", () =>
            WindowRules.DesktopHasAppWindow((uint)Environment.ProcessId, out var blocker)
                ? $"an app window is open: {WindowRules.Describe(blocker)}"
                : "windowless desktop (the dock locks itself open here)");
        Print(failures == 0 ? "passed" : $"{failures} failed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>A WinExe has no console: write to the one of the command prompt that started it, if any.</summary>
    static void Print(string line)
    {
        if (!_attached)
        {
            AttachConsole(-1);
            _attached = true;
        }
        try
        {
            Console.WriteLine(line);
        }
        catch (IOException)
        {
            // No console (started from Explorer): nothing to show.
        }
    }

    static bool _attached;
}

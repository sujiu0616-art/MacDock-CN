using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string? className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int processId);

    /// <summary>Handles <paramref name="args"/> if it is one of these commands; null when the dock should start instead.</summary>
    public static int? Run(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "--quit":
                return Quit() ? 0 : 1;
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

    /// <summary>写完配置后让运行中的 Dock 重读（配置也可能是 <c>--launchpad</c> 那个进程写的）。</summary>
    internal static void RequestReload() => Broadcast(ReloadMessageName);

    /// <summary>Post a registered message to the dock window so it reloads the config from disk.</summary>
    static void Broadcast(string messageName)
    {
        uint msg = RegisterWindowMessage(messageName);
        if (msg == 0) return;
        var hwnd = FindWindow(null, AppInfo.Name);
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Asks a running dock to quit and waits for it to be gone.</summary>
    static bool Quit()
    {
        var running = Process.GetProcessesByName(AppInfo.Name).Where(p => p.Id != Environment.ProcessId).ToList();
        if (running.Count == 0) return true;
        var dock = FindWindow(null, AppInfo.Name);
        if (dock != IntPtr.Zero) PostMessage(dock, RegisterWindowMessage(QuitMessageName), IntPtr.Zero, IntPtr.Zero);
        bool gone = running.All(p => p.WaitForExit(8000));
        if (!gone)
        {
            // Did not answer: stop it.
            foreach (var p in running.Where(p => !p.HasExited)) p.Kill();
        }
        return true;
    }

    static int SetAutostart(string? value)
    {
        var config = DockConfig.LoadOrCreate();
        if (value is "keep")
        {
            // 静默更新：保留用户当前的「开机时自动启动」设置，只把自启路径对账到刚安装的新 exe。
            AutoStart.Set(config.Settings.StartWithWindows);
            return 0;
        }
        bool on = value is "on" or "1" or "true";
        config.Settings.StartWithWindows = on;
        config.Save();
        AutoStart.Set(on);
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

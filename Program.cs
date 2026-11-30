using System.Runtime.CompilerServices;
using System.Windows;
using MacDock.Core;
using MacDock.UI;

namespace MacDock;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // 环境里的 ELECTRON_RUN_AS_NODE 会让 Electron 应用以纯 Node 模式跑：不建窗口、立刻退出 0。
        // 外壳若是从 Node 工具链的终端里拉起来的，这条变量会一直跟着它，再传给每一个子进程 ——
        // 表现就是"从 Dock 点 ZCode / 智谱清言没反应"（2026-11-22 实测：带它启动 exit 0，去掉就正常）。
        // 这里先记录再清掉，免得外壳把会话环境原样转交给应用。
        string? electronNode = Environment.GetEnvironmentVariable("ELECTRON_RUN_AS_NODE");
        if (!string.IsNullOrEmpty(electronNode))
        {
            Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", null);
            Log.Info($"Environment: ELECTRON_RUN_AS_NODE={electronNode} inherited - cleared for child processes");
        }

        // The guard runs this same app under another name, without any UI (see Core/Guard.cs).
        switch (args.FirstOrDefault())
        {
            case Guard.SpawnArg:
                return Guard.RunSpawner(args);
            case Guard.WatchArg:
                return Guard.RunGuard(args);
            case "--hide-taskbar":
                // 开机第一步：只把 Windows 任务栏藏起来（不加载 WPF、不建 Dock），几百毫秒就完成。
                // 但"替换任务栏"关掉之后就不该再藏：MacDock.vbs 是无条件跑这一步的，
                // 早先没有这个判断，重启后原生任务栏会被藏掉且再没人恢复（2026-11-04 实测）。
                if (DockConfig.LoadOrCreate().Settings.ReplaceTaskbar) TaskbarState.Hide();
                return 0;
            case "--restore-taskbar":
                // Emergency switch: shows the Windows taskbar whatever state it was left in.
                TaskbarState.Restore(force: true);
                return 0;
            case AutoStart.FallbackArg:
                TaskbarState.RestoreIfOrphaned();
                return 0;
            case "--launchpad":
                // 自测与验收入口：只开启动台，不接管任务栏、不建 Dock。
                return LaunchpadWindow.RunStandalone();
        }
        if (CommandLine.Run(args) is int code) return code;
        return RunDock();
    }

    // Kept out of Main so the guard never loads WPF.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunDock()
    {
        using var mutex = new Mutex(true, @"Local\MacDock.SingleInstance", out bool first);
        if (!first) return 0;
        return new App().Run();
    }
}

internal sealed class App : Application
{
    DockWindow? _dock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled exception");
            args.Handled = true;
        };
        // Last chance on a fatal crash; the guard covers the cases where not even this runs.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) Log.Error(ex, "Fatal error");
            TaskbarState.Restore(onlyForPid: Environment.ProcessId);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TaskbarState.Restore(onlyForPid: Environment.ProcessId);

        // Started at sign-in, possibly before Explorer has its taskbar: the tray and the app bars need it.
        if (Environment.GetCommandLineArgs().Contains(AutoStart.AutoStartArg)) WaitForExplorer();

        Theme.Refresh();
        var config = DockConfig.LoadOrCreate();
        // "替换任务栏"关着的时候，任何来源留下的隐藏都该在这一步撤销：
        // 开机那一步（--hide-taskbar）在旧版本里是无条件藏的，marker 的 owner 又是一个已经退出的进程，
        // 主进程按 pid 匹配恢复不到它 —— 表现就是"重启后 Windows 任务栏不见了"。
        if (!config.Settings.ReplaceTaskbar) TaskbarState.Restore(force: true);
        Loc.Init(config.Settings.Language);
        // 自启的真相在设置里：开着就补 Run 键/登录任务，关着就把残留清掉（安装包会无条件写入）。
        AutoStart.Reconcile(config.Settings.StartWithWindows);

        var backdrop = new BackdropWindow();
        backdrop.Show();
        _dock = new DockWindow(config, backdrop);
        _dock.Show();
    }

    static void WaitForExplorer()
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (TaskbarState.FindExplorerTray() == IntPtr.Zero && DateTime.UtcNow < deadline) Thread.Sleep(200);
        Thread.Sleep(500); // let it finish drawing its taskbar
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Always hand the reserved strip and the taskbar back.
        _dock?.ReleaseShell();
        base.OnExit(e);
    }
}

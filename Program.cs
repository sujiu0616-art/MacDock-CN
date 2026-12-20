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

        // 自测与验收入口：只开启动台，不建 Dock。
        if (args.FirstOrDefault() == "--launchpad") return LaunchpadWindow.RunStandalone();
        // Start-menu companion: create a new file without depending on Dock lifetime.
        if (args.FirstOrDefault() == "--new-file") return NewFileWindow.RunStandalone();
        if (CommandLine.Run(args) is int code) return code;
        return RunDock();
    }

    // Kept out of Main so command-line paths never load WPF.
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
        // Keep a record of fatal crashes that bypass the dispatcher handler.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) Log.Error(ex, "Fatal error");
        };

        // Started at sign-in, possibly before Explorer has its taskbar: the notification icon and the Dock's app bar need it.
        if (Environment.GetCommandLineArgs().Contains(AutoStart.AutoStartArg)) WaitForExplorer();

        Theme.Refresh();
        var config = DockConfig.LoadOrCreate();
        Theme.SetMode(config.Settings.Theme);
        Loc.Init(config.Settings.Language);
        // 自启的真相在设置里：开着就补 Run 键/登录任务，关着就把残留清掉（安装包会无条件写入）。
        AutoStart.Reconcile(config.Settings.StartWithWindows);

        // 玻璃是压在图标下面的一扇分层窗口（液态副本 + 墨水层）：先显示背板，主窗口拿它当 owner 压在它上面。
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
        // Always release the Dock's app-bar reservation, timers and hooks.
        _dock?.ReleaseShell();
        base.OnExit(e);
    }
}

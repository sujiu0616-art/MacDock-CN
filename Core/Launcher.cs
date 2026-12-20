using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MacDock.Core;

/// <summary>Result of one launch attempt: lets the Dock stop its launch bounce for the right reason.</summary>
internal readonly record struct LaunchResult(bool Started, bool Surfaced, int ProcessId, LaunchJob? Job = null)
{
    public static LaunchResult Failed => new(false, false, 0);
    public static LaunchResult AlreadySurfaced => new(false, true, 0);
}

internal static class Launcher
{
    /// <summary>Whether the item can be started elevated: a program, shortcut or script (not a Store app or a folder).</summary>
    public static bool CanRunAsAdmin(DockItem item)
    {
        var target = Environment.ExpandEnvironmentVariables(item.Target);
        return !item.IsStart && !item.IsFolder && !item.IsTrash && (File.Exists(target) || IsWindowsTerminal(item));
    }

    static bool IsWindowsTerminal(DockItem item) =>
        item.Target.Contains("Microsoft.WindowsTerminal", StringComparison.OrdinalIgnoreCase);

    const uint ASFW_ANY = 0xFFFFFFFF;
    const int ASFW_ANY_PID = -1;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool AllowSetForegroundWindow(uint processId);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb, lpFile, lpParameters, lpDirectory;
        public int nShow;
        public IntPtr hInstApp, lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon, hProcess;
    }

    const uint SEE_MASK_NOASYNC = 0x00000100;
    const uint SEE_MASK_FLAG_NO_UI = 0x00000400;
    const uint SEE_MASK_NOCLOSEPROCESS = 0x00000040;
    const int SW_SHOWNORMAL = 1;
    const int ERROR_CANCELLED = 1223;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetProcessId(IntPtr process);

    /// <summary>
    /// Starts the item with the "Run as administrator" verb. <paramref name="owner"/> must be a window of
    /// ours in front: UAC puts its prompt in front only when asked from the foreground window;
    /// otherwise the prompt can open behind the Dock or wait for attention instead.
    /// SEE_MASK_NOCLOSEPROCESS 让 runas 也拿到根进程 PID，Dock 才能按进程树判断窗口是否已经出现（提权重启后
    /// 真正弹窗的可能是子进程，例如 BandicamPortable → bdcam）。
    /// </summary>
    public static LaunchResult LaunchAsAdmin(DockItem item, IntPtr owner)
    {
        var target = ElevationTarget(item);
        var dir = Path.GetDirectoryName(target);
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI | SEE_MASK_NOCLOSEPROCESS,
            hwnd = owner,
            lpVerb = "runas",
            lpFile = target,
            lpParameters = string.IsNullOrEmpty(item.Config.Arguments) ? null : item.Config.Arguments,
            lpDirectory = File.Exists(target) && !string.IsNullOrEmpty(dir) ? dir : null,
            nShow = SW_SHOWNORMAL,
        };
        if (ShellExecuteEx(ref info))
        {
            int pid = 0;
            LaunchJob? job = null;
            if (info.hProcess != IntPtr.Zero)
            {
                job = LaunchJob.TryAttach(info.hProcess);
                try { pid = (int)GetProcessId(info.hProcess); }
                catch (Exception) { pid = 0; }
                MacDock.Interop.NativeMethods.CloseHandle(info.hProcess);
            }
            return new LaunchResult(true, false, pid, job);
        }
        int error = Marshal.GetLastWin32Error();
        if (error != ERROR_CANCELLED) // the user said no
            Log.Info($"Launching {item.Name} as administrator ({target}) failed: error {error}");
        return LaunchResult.Failed;
    }

    /// <summary>
    /// What to elevate. Store apps cannot be elevated through their shell path: Windows Terminal through
    /// its program alias.
    /// </summary>
    static string ElevationTarget(DockItem item)
    {
        if (IsWindowsTerminal(item))
        {
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
            return File.Exists(alias) ? alias : "wt.exe";
        }
        return Environment.ExpandEnvironmentVariables(item.Target);
    }

    /// <summary>
    /// 启动器在 manifest 里要求管理员权限的目标（无畏契约登录器、燕云 launcher 都是）。
    /// 这类 exe 走 <c>UseShellExecute=false</c> 的 CreateProcess 会直接抛 740，
    /// 必须先失败一次才知道 —— 记住它，之后直接走提权。
    /// </summary>
    static readonly HashSet<string> NeedsElevation = new(StringComparer.OrdinalIgnoreCase);

    const int ERROR_ELEVATION_REQUIRED = 740;

    /// <param name="owner">我们的前台窗口。提权回退要用它做 UAC 的 owner，否则提示框会缩在任务栏闪烁。</param>
    public static LaunchResult Launch(DockItem item, IntPtr owner = default)
    {
        try
        {
            var target = Environment.ExpandEnvironmentVariables(item.Target);
            // 已经是"进程在、窗口藏着"的状态（缩到托盘的客户端、Task Manager 的「最小化时隐藏」）：
            // 先把隐藏窗口叫回来，别去起第二个实例（单实例程序会立刻自己退出，看着像点了没反应）。
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && WindowActions.SurfaceHiddenWindows(target))
                return LaunchResult.AlreadySurfaced;
            // 已知要提权：直接交给 shell 弹 UAC，省掉一次注定失败的 CreateProcess。
            if (NeedsElevation.Contains(target))
                return LaunchAsAdmin(item, owner);
            // 让新进程有权把自己切到前台：否则它常被前台锁挡在别的窗口后面，看上去像"点了没反应"。
            try { AllowSetForegroundWindow(ASFW_ANY); } catch (Exception) { /* 非关键路径 */ }

            ProcessStartInfo psi;
            var dir = File.Exists(target) ? Path.GetDirectoryName(target) : null;
            bool viaExplorer = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || ShellItems.IsVirtual(target);
            if (viaExplorer)
            {
                // Packaged apps and shell folders open reliably through Explorer.
                psi = new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true };
            }
            else if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            {
                // 普通 exe 直接 CreateProcess：比绕 shell 快，也不会触发 shell 的额外检查。
                psi = new ProcessStartInfo(target)
                {
                    UseShellExecute = false,
                    Arguments = item.Config.Arguments ?? "",
                };
                if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                // Electron 应用看到这条变量会以纯 Node 模式跑（无窗口、秒退 0）。外壳自己启动时已经清过，
                // 这里再清一次：免得中途被别的父进程塞回来（UseShellExecute=false 才能改子进程环境）。
                psi.Environment.Remove("ELECTRON_RUN_AS_NODE");
            }
            else
            {
                // .lnk / .url / 其它：交给 shell 解析（它才知道快捷方式指向谁）。
                psi = new ProcessStartInfo(target) { UseShellExecute = true, Arguments = item.Config.Arguments ?? "" };
                if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
            }

            System.Diagnostics.Process? started;
            try
            {
                started = Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ERROR_ELEVATION_REQUIRED)
            {
                // 目标 manifest 写了 requireAdministrator：CreateProcess 拿它没辙，交给 shell 的 runas 动词。
                NeedsElevation.Add(target);
                Log.Info($"{item.Name}: needs elevation, relaunching through the shell");
                return LaunchAsAdmin(item, owner);
            }
            int pid = 0;
            LaunchJob? job = null;
            if (started is not null)
            {
                if (!viaExplorer)
                {
                    try
                    {
                        pid = started.Id;
                        job = LaunchJob.TryAttach(started.Handle);
                    }
                    catch (Exception) { pid = 0; job = null; }
                }
                AfterLaunch(item, target, started);
            }
            return new LaunchResult(true, false, pid, job);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Launching {item.Name}");
            return LaunchResult.Failed;
        }
    }

    /// <summary>
    /// 启动后只负责收尾（1.5 秒后看一眼退出码、释放进程对象），不再做任何"补救"动作：
    /// 以前这里会在程序秒退时走它自带的 elevate 助手、再把"被藏起来的窗口"叫回来 ——
    /// 那是给 bilibili 打的补丁，但会误伤单实例程序（第二次启动立刻退出的那种会被误判成失败并提权拉起，
    /// 窗口反而抓不回来）。要提权的程序请自己"以管理员身份运行"。
    /// </summary>
    static void AfterLaunch(DockItem item, string target, System.Diagnostics.Process started)
    {
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500).ConfigureAwait(false);
                try
                {
                    if (started.HasExited && started.ExitCode == 0)
                        Log.Info($"{item.Name}: exited by itself right after start (exit 0)");
                }
                catch (Exception ex)
                {
                    Log.Info($"{item.Name}: could not read the exit code ({ex.Message})");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Finishing the launch of {item.Name}");
            }
            finally
            {
                try { started.Dispose(); }
                catch (Exception ex) { Log.Info($"{item.Name}: disposing the process handle failed ({ex.Message})"); }
            }
        });
    }

}

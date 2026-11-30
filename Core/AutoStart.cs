using Microsoft.Win32;

namespace MacDock.Core;

/// <summary>Starting MacDock at sign-in, through the user's Run key (like any tray app).</summary>
internal static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    // Where Task Manager's "Startup apps" page records the entries the user disabled.
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "MacDock";
    const string FallbackValueName = "MacDockRestoreTaskbar";
    public const string FallbackArg = "--restore-taskbar-if-orphaned";

    public const string AutoStartArg = "--autostart";
    const string TaskName = "MacDock";

    static string Exe => Environment.ProcessPath!;

    /// <summary>
    /// 早期框架依赖版留下的 vbs 启动器（由它设置 DOTNET_ROOT）。现在的安装包是自包含的，
    /// 快捷方式与 Run 键都直接指向 MacDock.exe；只有老安装目录里还留着 MacDock.vbs 时才会走到这里。
    /// </summary>
    static string? Launcher
    {
        get
        {
            try
            {
                var folder = Path.GetDirectoryName(Path.GetDirectoryName(Exe));
                if (folder is null) return null;
                var launcher = Path.Combine(folder, "MacDock.vbs");
                return File.Exists(launcher) ? launcher : null;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Locating the legacy launcher");
                return null;
            }
        }
    }

    /// <summary>The command Windows runs at sign-in: the launcher when it exists, else this exe.</summary>
    static string Command => Launcher is { } launcher
        ? $"\"{Path.Combine(Environment.SystemDirectory, "wscript.exe")}\" \"{launcher}\" {AutoStartArg}"
        : $"\"{Exe}\" {AutoStartArg}";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey);
                if (run?.GetValue(ValueName) is not string command
                    || !string.Equals(command, Command, StringComparison.OrdinalIgnoreCase)) return false;
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                // Odd first byte = disabled in Task Manager.
                return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Reading the autostart entry");
                return false;
            }
        }
    }

    /// <summary>
    /// With the "start with Windows" setting on, keeps the Run entry pointing at this copy of MacDock
    /// (it may have moved). Leaves alone an entry the user disabled in Task Manager.
    /// </summary>
    public static void Ensure()
    {
        RemoveLegacyEntries();
        try
        {
            // 用户在任务管理器"启动"页明确禁用过这条自启：保持禁用，不要去补 Run 键，
            // 更不能建登录计划任务 —— 否则设置里看起来"已禁用"，计划任务照样把 Dock 拉起来。
            if (RunDisabledByUser())
            {
                if (RunSchtasks($"/Query /TN \"{TaskName}\"").Code == 0)
                {
                    RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
                    Log.Info("Autostart disabled in Task Manager: sign-in task removed");
                }
                return;
            }

            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (!(run.GetValue(ValueName) is string command && string.Equals(command, Command, StringComparison.OrdinalIgnoreCase)))
                {
                    run.SetValue(ValueName, Command);
                    Log.Info($"Autostart set: {Command}");
                }
            }
            EnsureLogonTask();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Setting the autostart entry");
        }
    }

    /// <summary>任务管理器把 Run 项禁用时会写 StartupApproved（首字节奇数 = 已禁用）。</summary>
    static bool RunDisabledByUser()
    {
        try
        {
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is byte[] { Length: > 0 } flags && (flags[0] & 1) != 0;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the autostart approval state");
            return false;
        }
    }

    /// <summary>The start-up entries of the first versions (called WinDock) pointed at an executable that is gone: remove them.</summary>
    static void RemoveLegacyEntries()
    {
        try
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
                run?.DeleteValue("WinDock", throwOnMissingValue: false);
            using (var runOnce = Registry.CurrentUser.OpenSubKey(RunOnceKey, writable: true))
                runOnce?.DeleteValue("WinDockRestoreTaskbar", throwOnMissingValue: false);
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
                approved?.DeleteValue("WinDock", throwOnMissingValue: false);
            if (RunSchtasks("/Query /TN \"WinDock\"").Code == 0) RunSchtasks("/Delete /TN \"WinDock\" /F");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Removing the autostart entries of the first version");
        }
    }

    /// <summary>
    /// While the taskbar is hidden, a one-shot entry restores it at the next sign-in if no MacDock
    /// hid it again by then: covers a power cut, a forced restart or a disabled autostart.
    /// Windows deletes RunOnce entries before running them.
    /// </summary>
    public static void SetRestoreFallback(bool enabled)
    {
        try
        {
            using var runOnce = Registry.CurrentUser.CreateSubKey(RunOnceKey);
            if (enabled) runOnce.SetValue(FallbackValueName, $"{Command} {FallbackArg}");
            else runOnce.DeleteValue(FallbackValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Setting the sign-in taskbar restore");
        }
    }

    /// <summary>
    /// 当前进程是不是仓库里的开发构建（app\bin\Debug|Release）。开发版不能改装机版的自启：
    /// 以前跑一次 Debug，`EnsureLogonTask` 会把登录任务和 Run 键都改写成 Debug 路径，
    /// 下次开机拉起的是 bin\Debug 里的副本（2026-11-30 实测踩到）。
    /// 显式的 <c>--set-autostart</c> / 设置窗口开关不受影响（那是用户主动操作）。
    /// </summary>
    public static bool IsDevBuild =>
        Exe.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
        || Exe.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 让"设置里的 StartWithWindows"成为唯一真相：开着就确保存在，关着就把 Run 键与登录任务都清掉。
    /// 安装器按安装选项写好自启；应用每次启动对账，覆盖用户在设置里改过、或安装器漏掉的情况。
    /// 开发构建跳过（见 <see cref="IsDevBuild"/>），避免把装机版自启改写到 bin\Debug。
    /// </summary>
    public static void Reconcile(bool enabled)
    {
        if (IsDevBuild)
        {
            Log.Info("Autostart: dev build, leaving the installed entries alone");
            return;
        }
        if (enabled) Ensure();
        else Set(false);
    }

    public static void Set(bool enabled)
    {
        try
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) run.SetValue(ValueName, Command);
                else run.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            // Drop a "disabled" flag Task Manager may have left, or enabling would do nothing.
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
                approved?.DeleteValue(ValueName, throwOnMissingValue: false);
            if (enabled) EnsureLogonTask();
            else RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Setting the autostart entry");
        }
    }

    /// <summary>
    /// Windows holds back <c>Run</c> entries for 10-15 seconds after sign-in. A scheduled task with a
    /// logon trigger starts at once, so the dock and the menu bar are up with the desktop.
    /// The Run entry stays as a fallback (the single-instance mutex makes the second start a no-op).
    /// </summary>
    static void EnsureLogonTask()
    {
        try
        {
            string userId = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            // Through the launcher when it exists: it is what sets DOTNET_ROOT.
            string StartTarget = Launcher is null ? Exe : Path.Combine(Environment.SystemDirectory, "wscript.exe");
            string StartArguments = Launcher is { } startLauncher ? $"\"{startLauncher}\" {AutoStartArg}" : AutoStartArg;
            string xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo><Description>Starts MacDock at sign-in, without the delay of Run entries.</Description></RegistrationInfo>
                  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{System.Security.SecurityElement.Escape(userId)}</UserId><Delay>PT0S</Delay></LogonTrigger></Triggers>
                  <Principals><Principal id="Author"><UserId>{System.Security.SecurityElement.Escape(userId)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>4</Priority>
                  </Settings>
                  <Actions Context="Author"><Exec><Command>{System.Security.SecurityElement.Escape(StartTarget)}</Command><Arguments>{System.Security.SecurityElement.Escape(StartArguments)}</Arguments></Exec></Actions>
                </Task>
                """;
            // Already there and pointing at this copy of MacDock (directly or through the launcher): nothing to do.
            var query = RunSchtasks($"/Query /TN \"{TaskName}\" /XML");
            string expected = System.Security.SecurityElement.Escape(Launcher ?? Exe);
            if (query.Code == 0 && query.Output.Contains(expected, StringComparison.OrdinalIgnoreCase)) return;

            var file = Path.Combine(Path.GetTempPath(), "macdock-task.xml");
            try
            {
                File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
                var result = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
                Log.Info(result.Code == 0
                    ? "Sign-in scheduled task created"
                    : $"Scheduled task not created (code {result.Code}): {result.Output.Trim()}");
            }
            finally
            {
                try { File.Delete(file); }
                catch (Exception ex) { Log.Error(ex, "Removing the scheduled-task XML"); }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Creating the scheduled task");
        }
    }

    static (int Code, string Output) RunSchtasks(string args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null) return (-1, "schtasks did not start");
        // 必须并发读两个管道：/Query /XML 的输出可能超过管道缓冲区，先 WaitForExit 会把它卡死。
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15_000))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) { Log.Error(ex, "Killing a stuck schtasks"); }
            return (-1, "schtasks did not exit within 15s");
        }
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }
}

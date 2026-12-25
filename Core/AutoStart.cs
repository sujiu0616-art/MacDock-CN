using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace MacDock.Core;

/// <summary>
/// 开机自启：HKCU Run 键（底线保障）+ 登录计划任务 <c>MacDock</c>（避免 Run 延迟 10~15 秒，登录即拉起）。
///
/// 计划任务优先走进程内 Task Scheduler COM（<c>Schedule.Service</c>），避免每次启动都拉起多个
/// <c>schtasks.exe</c> 进程被安全软件/沙箱按进程名拦截；COM 不可用时自动回退单次精简 <c>schtasks</c>。
/// 开机对账通过 <see cref="ReconcileAsync"/> 在后台线程执行，不阻塞 UI 线程；代次号保证“用户刚关掉自启，
/// 开机后台的旧对账”不会把自启又建回来。
/// </summary>
internal static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string AppRegKey = @"Software\MacDock";
    const string LegacyCleanupValue = "LegacyAutostartCleanupVersion";
    const int LegacyCleanupVersion = 1;

    const string ValueName = "MacDock";
    public const string AutoStartArg = "--autostart";
    const string TaskName = "MacDock";

    const int TaskCreateOrUpdate = 6;   // TASK_CREATE_OR_UPDATE
    const int TaskLogonInteractiveToken = 3; // TASK_LOGON_INTERACTIVE_TOKEN

    static readonly object SchedulerGate = new();
    static int _desiredGeneration;

    static string Exe => Environment.ProcessPath!;
    static string Command => $"\"{Exe}\" {AutoStartArg}";

    /// <summary>
    /// 是否以“登录自启”方式启动。只由真正的登录自启（Run 键 / 计划任务）传 --autostart：
    /// 安装器更新后的 RelaunchAfterUpdate 刻意不带此参数，避免更新重启误拉起 OpenAtStart 应用和开机滑入。
    /// </summary>
    public static bool IsAutoStartLaunch =>
        Environment.GetCommandLineArgs().Contains(AutoStartArg, StringComparer.Ordinal);

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey);
                if (run?.GetValue(ValueName) is not string command || !IsOurCommand(command)) return false;
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Reading the autostart entry");
                return false;
            }
        }
    }

    static bool IsOurCommand(string command) =>
        string.Equals(command, Command, StringComparison.OrdinalIgnoreCase)
        || (IsDevBuild
            && command.Contains("MacDock", StringComparison.OrdinalIgnoreCase)
            && command.Contains(AutoStartArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>当前进程是不是仓库里的开发构建（app\bin\Debug|Release）。开发版自动对账不动已安装的自启。</summary>
    public static bool IsDevBuild =>
        Exe.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
        || Exe.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);

    /// <summary>后台执行开机自启对账（Program.OnStartup 用）。旧的未完成对账会被新的开关操作取代。</summary>
    public static void ReconcileAsync(bool enabled)
    {
        int generation = Interlocked.Increment(ref _desiredGeneration);
        if (IsDevBuild)
        {
            Log.Info("Autostart: dev build, leaving the installed entries alone");
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                lock (SchedulerGate)
                {
                    if (generation != Volatile.Read(ref _desiredGeneration))
                    {
                        Log.Info("Autostart: skipped stale startup reconcile");
                        return;
                    }
                    ReconcileCore(enabled);
                }
            }
            catch (Exception ex) { Log.Error(ex, "Background autostart reconcile"); }
        });
    }

    /// <summary>同步对账（供需要等待完成的调用方；自动启动请用 <see cref="ReconcileAsync"/>）。</summary>
    public static void Reconcile(bool enabled)
    {
        int generation = Interlocked.Increment(ref _desiredGeneration);
        if (IsDevBuild)
        {
            Log.Info("Autostart: dev build, leaving the installed entries alone");
            return;
        }
        lock (SchedulerGate)
        {
            if (generation != Volatile.Read(ref _desiredGeneration)) return;
            ReconcileCore(enabled);
        }
    }

    static void ReconcileCore(bool enabled)
    {
        if (enabled) EnsureCore();
        else if (!SetCore(false)) Log.Info("Autostart off did not complete; the sign-in task may remain");
    }

    static void EnsureCore()
    {
        RemoveLegacyEntriesOnce();
        try
        {
            if (RunDisabledByUser())
            {
                if (DeleteLogonTask()) Log.Info("Autostart disabled in Task Manager: sign-in task removed");
                return;
            }

            WriteRunValue(enabled: true);
            EnsureLogonTask();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Setting the autostart entry");
        }
    }

    public static void Set(bool enabled)
    {
        int generation = Interlocked.Increment(ref _desiredGeneration);
        lock (SchedulerGate)
        {
            if (generation != Volatile.Read(ref _desiredGeneration)) return;
            try { SetCore(enabled); }
            catch (Exception ex) { Log.Error(ex, "Setting the autostart entry"); }
        }
    }

    /// <summary>后台执行设置自启（设置页用：安全软件拦截 schtasks 时最长要等 15 秒，不能卡 UI 线程）。</summary>
    public static void SetAsync(bool enabled)
    {
        int generation = Interlocked.Increment(ref _desiredGeneration);
        _ = Task.Run(() =>
        {
            try
            {
                lock (SchedulerGate)
                {
                    if (generation != Volatile.Read(ref _desiredGeneration)) return;
                    SetCore(enabled);
                }
            }
            catch (Exception ex) { Log.Error(ex, "Setting the autostart entry"); }
        });
    }

    /// <summary>打开：写 Run 键并确保登录计划任务；关闭：先删计划任务，删不掉就保留 Run 键（状态保持一致），返回 false。</summary>
    static bool SetCore(bool enabled)
    {
        RemoveLegacyEntriesOnce();
        if (enabled)
        {
            WriteRunValue(true);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(ValueName, throwOnMissingValue: false);
            EnsureLogonTask();
            return true;
        }
        if (!DeleteLogonTask())
        {
            Log.Info("Autostart off: the sign-in task could not be removed; keeping the Run entry");
            return false;
        }
        WriteRunValue(false);
        return true;
    }

    static void WriteRunValue(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            if (run?.GetValue(ValueName) is not string current || !string.Equals(current, Command, StringComparison.OrdinalIgnoreCase))
            {
                run?.SetValue(ValueName, Command);
                Log.Info($"Autostart set: {Command}");
            }
        }
        else
        {
            run?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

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

    /// <summary>
    /// 旧 WinDock 启动项只清一次：用 HKCU\Software\MacDock 下的版本值记住，不再每次启动都去查询
    /// 早已不存在的 WinDock 计划任务。
    /// </summary>
    static void RemoveLegacyEntriesOnce()
    {
        try
        {
            using (var appKey = Registry.CurrentUser.OpenSubKey(AppRegKey))
                if (appKey?.GetValue(LegacyCleanupValue) is int version && version >= LegacyCleanupVersion)
                    return;
        }
        catch (Exception ex) { Log.Error(ex, "Reading legacy cleanup marker"); }

        bool taskGone = false;
        try
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
                run?.DeleteValue("WinDock", throwOnMissingValue: false);
            using (var runOnce = Registry.CurrentUser.OpenSubKey(RunOnceKey, writable: true))
            {
                runOnce?.DeleteValue("WinDockRestoreTaskbar", throwOnMissingValue: false);
                runOnce?.DeleteValue("MacDockRestoreTaskbar", throwOnMissingValue: false);
            }
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
                approved?.DeleteValue("WinDock", throwOnMissingValue: false);

            taskGone = DeleteTaskByName("WinDock", out string legacyDetail);
            if (!taskGone && !string.IsNullOrWhiteSpace(legacyDetail)) Log.Info("Legacy task delete: " + legacyDetail.Trim());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Removing the autostart entries of the first version");
        }
        if (!taskGone) return;   // 旧任务没清掉就不写"已清理"标记，下次启动再试

        try
        {
            using var appKey = Registry.CurrentUser.CreateSubKey(AppRegKey);
            appKey?.SetValue(LegacyCleanupValue, LegacyCleanupVersion, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log.Error(ex, "Writing legacy cleanup marker"); }
    }

    // ── 计划任务：优先进程内 COM，失败回退精简 schtasks ────────────────────────

    static void EnsureLogonTask()
    {
        string userId = WindowsIdentity.GetCurrent().Name;
        string xml = BuildTaskXml(userId, Exe);

        if (TryEnsureLogonTaskViaCom(xml, out string comResult))
        {
            if (comResult.Length > 0) Log.Info(comResult);
            return;
        }
        Log.Info($"Task Scheduler COM unavailable, falling back to schtasks ({comResult})");

        // 回退直接一次 /Create /F（幂等覆盖为相同定义），省掉先 /Query 再解析 UTF-16 XML 的两个进程与编码坑。
        string file = Path.Combine(Path.GetTempPath(), $"macdock-task-{Environment.ProcessId}-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            var result = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
            Log.Info(result.Code == 0
                ? "Sign-in scheduled task created (via schtasks fallback)"
                : $"Scheduled task not created (code {result.Code}): {result.Output.Trim()}");
        }
        catch (Exception ex) { Log.Error(ex, "Creating the scheduled task (fallback)"); }
        finally
        {
            try { File.Delete(file); }
            catch (Exception ex) { Log.Error(ex, "Removing the scheduled-task XML"); }
        }
    }

    static bool DeleteLogonTask()
    {
        bool ok = DeleteTaskByName(TaskName, out string detail);
        if (!ok && !string.IsNullOrWhiteSpace(detail)) Log.Info("Sign-in task delete: " + detail.Trim());
        return ok;
    }

    static bool TryEnsureLogonTaskViaCom(string xml, out string result)
    {
        result = "";
        string userId = WindowsIdentity.GetCurrent().Name;
        object? service = null, folder = null, task = null, actions = null, action = null, registered = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) { result = "Schedule.Service ProgID not found"; return false; }
            service = Activator.CreateInstance(serviceType);
            if (service is null) { result = "Schedule.Service instance creation returned null"; return false; }

            dynamic s = service;
            s.Connect();
            folder = s.GetFolder("\\");
            dynamic f = folder;

            bool found;
            try
            {
                task = f.GetTask("\\" + TaskName);
                found = task is not null;
            }
            catch (Exception ex) when (IsTaskNotFound(ex))
            {
                found = false;
            }

            if (found)
            {
                dynamic t = task!;
                actions = t.Definition.Actions;
                int count = Convert.ToInt32(((dynamic)actions!).Count);
                if (count >= 1)
                {
                    action = ((dynamic)actions).Item(1);
                    string? path = ((dynamic)action).Path as string;
                    string? args = ((dynamic)action).Arguments as string;
                    if (IsTaskActionMatching(path, args, Exe))
                    {
                        result = ""; // 已指向当前 exe 和 --autostart：不写盘、不刷任务定义
                        return true;
                    }
                }
            }

            registered = f.RegisterTask(TaskName, xml, TaskCreateOrUpdate, userId, "", TaskLogonInteractiveToken, "");
            result = "Sign-in scheduled task created or updated";
            return true;
        }
        catch (Exception ex)
        {
            result = ex.Message;
            return false;
        }
        finally
        {
            ReleaseCom(action);
            ReleaseCom(actions);
            ReleaseCom(registered);
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    static bool DeleteTaskByName(string name, out string detail)
    {
        detail = "";
        object? service = null, folder = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) throw new InvalidOperationException("Schedule.Service ProgID not found");
            service = Activator.CreateInstance(serviceType);
            dynamic s = service!;
            s.Connect();
            folder = s.GetFolder("\\");
            dynamic f = folder;
            try { f.DeleteTask(name, 0); return true; }
            catch (Exception ex) when (IsTaskNotFound(ex)) { return true; } // 本来就不存在 = 删除目标已达成
        }
        catch
        {
            // COM 不可用：回退一次 schtasks /Delete
            var result = RunSchtasks($"/Delete /TN \"{name}\" /F");
            if (result.Code == 0) return true;
            detail = result.Output;
            return false;
        }
        finally
        {
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    internal static bool IsTaskActionMatching(string? actionPath, string? actionArgs, string expectedExe)
    {
        static string NormPath(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            string s = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
            try { if (Path.IsPathFullyQualified(s)) s = Path.GetFullPath(s); } catch { }
            return s.TrimEnd('\\').ToUpperInvariant();
        }
        if (!string.Equals(NormPath(actionPath), NormPath(expectedExe), StringComparison.Ordinal)) return false;
        string args = (actionArgs ?? "").Trim().Trim('"').Trim();
        return string.Equals(args, AutoStartArg, StringComparison.Ordinal);
    }

    static bool IsTaskNotFound(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is COMException com
                && (com.HResult == unchecked((int)0x8004130F) || com.HResult == unchecked((int)0x80070002)))
                return true;
        }
        return false;
    }

    static void ReleaseCom(object? obj)
    {
        try { if (obj is not null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj); }
        catch { }
    }

    static string BuildTaskXml(string userId, string exe)
    {
        string user = SecurityElement.Escape(userId);
        string target = SecurityElement.Escape(exe);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts MacDock at sign-in, without the delay of Run entries.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId><Delay>PT0S</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{target}</Command><Arguments>{AutoStartArg}</Arguments></Exec></Actions>
            </Task>
            """;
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

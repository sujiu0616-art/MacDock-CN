using System;
using System.Runtime.InteropServices;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

internal static class WindowActions
{
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr hwnd);
    static readonly IntPtr HWND_TOP = IntPtr.Zero;
    static int _activateGeneration;

    /// <summary>Restores (if minimized) and brings a window to the front.</summary>
    public static void Activate(IntPtr hwnd)
    {
        int generation = System.Threading.Interlocked.Increment(ref _activateGeneration);
        // 先看看前台是不是 explorer 的"任务切换"遮罩：它盖住整个工作区，会把之后所有点击吃掉，
        // 用户看到的就是"窗口出来了但点不动"。它不一定是用户按 Alt+Tab 弄出来的 ——
        // 按 Win、点任务栏缩略图都会留下它。
        DismissTaskSwitcherOverlay();

        // 句柄可能是托盘消息窗口 / tooltip / Electron 的内部 Chromium 窗口这类假窗口：
        // 先按进程把真正的主窗口叫回来。叫不回来就继续按原句柄走，别在这里提前收工
        // （早先直接 return，结果"应用有窗口但唤不起来"时什么都不做）。
        if (!IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) == 0)
        {
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != 0 && SurfaceHiddenWindowsOfPid(owner)) return;
        }
        // 未响应的窗口：ShowWindow / SetFocus 这类同步跨进程调用会把我们的 UI 线程一起拖死，
        // 只投递一条恢复请求就返回（等它自己活过来）。
        bool hung = !IsResponsive(hwnd);
        if (hung)
        {
            Log.Info($"Activate: hwnd {hwnd} is not responding; posting a restore request only");
            if (IsIconic(hwnd)) PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)0xF120 /* SC_RESTORE */, IntPtr.Zero);
            return;
        }
        if (IsIconic(hwnd))
        {
            // ShowWindowAsync 对部分程序不起作用（任务管理器就是其中之一）：同步 ShowWindow 再补一条 SC_RESTORE。
            ShowWindow(hwnd, SW_RESTORE);
            if (IsIconic(hwnd)) PostMessage(hwnd, WM_SYSCOMMAND, (IntPtr)0xF120 /* SC_RESTORE */, IntPtr.Zero);
        }
        ForceForeground(hwnd);
        ConfirmForeground(hwnd, generation);
    }

    /// <summary>目标窗口的消息泵还在不在（120ms 内是否应答 WM_NULL）。</summary>
    static bool IsResponsive(IntPtr hwnd) =>
        SendMessageTimeout(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out _) != IntPtr.Zero;

    /// <summary>
    /// 激活之后**确认**前台真的换了。SetForegroundWindow 返回 true 却没真正交接的情况很常见
    /// （前台锁 + 应用自己又把焦点抢回去），表现就是"窗口弹出来了但点不动，再点一次任务栏才行"。
    /// 这里在 90ms 后复查一次，不对就再抢一遍；期间用户点了别的图标（代次变了）就立刻作废。
    /// </summary>
    static void ConfirmForeground(IntPtr hwnd, int generation)
    {
        if (GetForegroundWindow() == hwnd) return;
        System.Threading.Tasks.Task.Run(() =>
        {
            // 连追三轮：Electron / Qt 应用拿到焦点后常常又把自己的另一个窗口或主窗口抢回去，
            // 一轮不够（实测 Electron 应用在前台时，第一轮之后前台又跑回去）。
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                System.Threading.Thread.Sleep(120);
                if (generation != System.Threading.Volatile.Read(ref _activateGeneration)) return;
                try
                {
                    if (GetForegroundWindow() == hwnd) return;
                    bool ok = ForceForeground(hwnd);
                    Log.Info(ok
                        ? $"Activate: foreground re-taken for hwnd {hwnd} (attempt {attempt})"
                        : $"Activate: hwnd {hwnd} still not in front after attempt {attempt} (fg={GetForegroundWindow()})");
                    if (ok && GetForegroundWindow() == hwnd) return;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Re-taking the foreground");
                    return;
                }
            }
        });
    }

    /// <summary>
    /// 逐级降级地把窗口切到前台。Windows 的前台锁会让 SetForegroundWindow 直接返回 false，
    /// 单靠它 + SwitchToThisWindow 会"点了没反应"（用户会描述成应用无响应）。
    /// </summary>
    static bool ForceForeground(IntPtr hwnd)
    {
        // 已经就绪就直接返回，**不要**再走一遍 BringWindowToTop / SetWindowPos / SetActiveWindow：
        // 那会让窗口重新走一次"非活动 -> 活动"，标题栏按钮跟着重绘（用户看到"叉号闪一下"）。
        if (ForegroundReady(hwnd)) return true;

        // 注意：这里**不能**图省事只做 SetForegroundWindow。最小化的窗口被 ShowWindow(SW_RESTORE)
        // 叫回来之后，如果不再 BringWindowToTop / SetWindowPos，它可能仍然压在别的窗口下面：
        // 此时 GetForegroundWindow / active / focus 全都指向它，点击却落在上面那个窗口上
        // —— 就是"假激活"。所以只要不是已就绪，就走完整序列把层级也一起提上来。

        // 先无条件走一遍完整序列，最后才判定成败。
        // 为什么不再"SetForegroundWindow 成功就收工"：实测 Electron / Qt 应用会出现
        // "GetForegroundWindow() 已经是目标窗口，但目标线程的 active/focus 还是空的"，
        // 也就是窗口占着前台的名分、却不接收输入（用户：窗口出来了，点不动）。
        // 跨进程 SetFocus 必须在 AttachThreadInput 之后才有效，所以 attach 这一步不能跳。
        var foreground = GetForegroundWindow();
        uint current = GetCurrentThreadId();
        uint targetThread = GetWindowThreadProcessId(hwnd, out _);
        uint foregroundThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;

        bool attachedFg = false, attachedTarget = false;
        try
        {
            if (SetForegroundWindow(hwnd) && ForegroundReady(hwnd)) return true;

            if (foregroundThread != 0 && foregroundThread != current)
                attachedFg = AttachThreadInput(current, foregroundThread, true);
            if (targetThread != 0 && targetThread != current && targetThread != foregroundThread)
                attachedTarget = AttachThreadInput(current, targetThread, true);

            BringWindowToTop(hwnd);
            SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SetFocus(hwnd);
            SetActiveWindow(hwnd);
            if (SetForegroundWindow(hwnd) && ForegroundReady(hwnd))
            {
                Log.Info($"Activate ok (attach) hwnd={hwnd}");
                return true;
            }
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(current, targetThread, false);
            if (attachedFg) AttachThreadInput(current, foregroundThread, false);
        }

        // 最后一招只用 SwitchToThisWindow。
        // 注意：**不要再模拟 ALT 按下/抬起** —— 裸发 ALT 会把系统的"任务切换遮罩"
        // （explorer / XamlExplorerHostIslandWindow，标题"任务切换"）唤起来并卡在最前面，
        // 表现就是"窗口能拖、但内容区点击全都没反应"。已实测踩过这个坑。
        SwitchToThisWindow(hwnd, true);
        if (ForegroundReady(hwnd)) return true;

        // 真的最后一招：借 Explorer 的激活通道（和点任务栏按钮是同一条路）。
        // 这条路不受前台锁约束 —— 我们自己的 SetForegroundWindow 在"点击被判给 explorer"之后
        // 会时灵时不灵，而那正是"窗口弹出来却点不动、再点一次任务栏才好"的来源。
        if (ActivateViaTaskbar(hwnd))
        {
            if (ForegroundReady(hwnd)) return true;
        }

        Log.Info($"Activate: could not bring hwnd {hwnd} to the front (error {Marshal.GetLastWin32Error()})");
        return false;
    }

    /// <summary>
    /// "真的可以操作了"的判据：它必须是前台窗口，**并且**它所在线程的 active/focus 已经指到它。
    /// 只看 GetForegroundWindow 不够 —— 会出现前台名分在、输入没接管的状态。
    /// </summary>
    static bool ForegroundReady(IntPtr hwnd)
    {
        if (GetForegroundWindow() != hwnd) return false;
        uint thread = GetWindowThreadProcessId(hwnd, out _);
        if (thread == 0) return true;
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(thread, ref info)) return true;   // 查不到就按可用处理，别卡死
        if (info.hwndActive != IntPtr.Zero && info.hwndActive != hwnd && info.hwndFocus == IntPtr.Zero)
            return false;                                        // 线程的 active 指着别的窗口且没焦点
        return info.hwndActive == hwnd || info.hwndFocus != IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public int caretLeft, caretTop, caretRight, caretBottom;   // RECT rcCaret（用 4 个 int 保持布局一致）
    }

    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO info);
    [DllImport("user32.dll")] static extern IntPtr SetActiveWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr hwnd, bool enable);

    // ── Explorer 的激活通道 ──────────────────────────────────────────────
    // ITaskbarList3::ActivateTab 与"点击任务栏按钮"等价。只声明到 ActivateTab 为止（vtable 前缀必须一致）。
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    class TaskbarList { }

    static ITaskbarList3? _taskbarList;

    static bool ActivateViaTaskbar(IntPtr hwnd)
    {
        try
        {
            _taskbarList ??= (ITaskbarList3)new TaskbarList();
            _taskbarList.HrInit();
            _taskbarList.ActivateTab(hwnd);
            return true;
        }
        catch (Exception ex)
        {
            Log.Info("ActivateTab failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Minimizes through the window's own system command, so the app sees it and animates.</summary>
    public static void Minimize(IntPtr hwnd) => PostMessage(hwnd, WM_SYSCOMMAND, SC_MINIMIZE, IntPtr.Zero);

    /// <summary>
    /// 应用的消息窗口/托盘宿主/输入法窗口不是"主窗口"，但它们往往有标题、面积也不小：
    /// Qt 系应用的消息窗口（<c>*TrayIconMessageWindow</c>）往往是 1920×1067，\r?\n    /// 按面积挑必然挑到它，于是会弹出一个空白窗口（实测）。
    /// </summary>
    static string TitleOf(IntPtr hwnd)
    {
        int length = GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var buffer = new System.Text.StringBuilder(length + 1);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    static bool IsInternalWindow(IntPtr hwnd)
    {
        string cls = GetClassName(hwnd);
        string title = TitleOf(hwnd);
        static bool Looks(string s) =>
            s.Contains("MessageWindow", StringComparison.OrdinalIgnoreCase)
            || s.Contains("NotifyIcon", StringComparison.OrdinalIgnoreCase)
            || s.Contains("TrayIcon", StringComparison.OrdinalIgnoreCase)
            || s.Contains("TrayHost", StringComparison.OrdinalIgnoreCase);
        if (Looks(cls) || Looks(title)) return true;
        return cls is "IME" or "MSCTFIME UI" or "Base_PowerMessageWindow";
    }

    /// <summary>
    /// 在一堆隐藏/最小化的顶层窗口里挑"主窗口"：优先用系统认定的那个（Process.MainWindowHandle），
    /// 其次才在候选里挑非 owned、面积最大的。挑错窗口是"窗口弹出来了但点不动/弹空白窗"的直接原因。
    /// </summary>
    static IntPtr PickMainWindow(uint pid, List<IntPtr> candidates)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            var main = process.MainWindowHandle;
            if (main != IntPtr.Zero && candidates.Contains(main)) return main;
        }
        catch (Exception)
        {
            // 进程已退出/读不到：走下面的兜底
        }

        IntPtr best = IntPtr.Zero;
        long bestArea = -1;
        foreach (var hwnd in candidates)
        {
            if (IsInternalWindow(hwnd)) continue;
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) continue;   // 有 owner：对话框/附属窗口
            if (!GetWindowRect(hwnd, out var rect)) continue;
            long area = (long)rect.Width * rect.Height;
            if (area > bestArea) { bestArea = area; best = hwnd; }
        }
        return best != IntPtr.Zero ? best : candidates[0];
    }

    /// <summary>
    /// 再启动一次应用自己，让它按自己的逻辑从托盘恢复（单实例机制会把请求转给已运行实例）。
    /// 这是"关闭到托盘"类应用的可靠恢复路径 —— 外部 ShowWindow 只会让它"看得见但不吃输入"。
    /// </summary>
    static void RelaunchToRestore(uint pid)
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                string? exe = null;
                using (var process = System.Diagnostics.Process.GetProcessById((int)pid))
                    exe = process.MainModule?.FileName;
                if (string.IsNullOrEmpty(exe))
                {
                    Log.Info($"Re-launch skipped: cannot read the executable of pid {pid}");
                    return;
                }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
                Log.Info($"Re-launched {exe} so the app restores itself from the tray");
            }
            catch (Exception ex)
            {
                Log.Info("Re-launch failed: " + ex.Message);
            }
        });
    }

    /// <summary>把某个可执行文件对应进程里 隐藏/最小化 的顶层窗口叫回来；true = 已经叫回来了，不要再起新实例。</summary>
    public static bool SurfaceHiddenWindows(string executable)
    {
        if (string.IsNullOrEmpty(executable)) return false;
        string stem = System.IO.Path.GetFileNameWithoutExtension(executable);
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(stem))
        {
            try
            {
                if (!string.IsNullOrEmpty(process.MainModule?.FileName)
                    && !string.Equals(process.MainModule!.FileName, executable, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            catch (Exception)
            {
                // 提权进程读不到路径：按进程名当候选
            }
            if (SurfaceHiddenWindowsOfPid((uint)process.Id)) return true;
        }
        return false;
    }

    /// <summary>按进程 id 把藏着或最小化的顶层窗口叫回来（跳过工具窗口与无标题的内部窗口）。</summary>
    public static bool SurfaceHiddenWindowsOfPid(uint pid)
    {
        var revealed = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != pid) return true;
            long ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            if ((ex & 0x80L) != 0) return true;                 // WS_EX_TOOLWINDOW
            if (GetWindowTextLength(hwnd) == 0) return true;      // 内部窗口
            if (IsInternalWindow(hwnd)) return true;              // 消息窗口 / 托盘宿主 / 输入法
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) revealed.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        if (revealed.Count == 0) return false;

        // 只唤起**一个主窗口**。早先这里把所有隐藏窗口全 ShowWindow 一遍：
        // 托盘类应用"关闭到托盘"后会有多个隐藏窗口（主窗 + 若干子窗），一次全弹出来之后
        // 前台却被设在 revealed[0]（很可能是聊天窗），用户看到的就是"窗口出来了却点不动"
        // （实测日志：Surfaced 5 window(s) of pid 18612）。
        var target = PickMainWindow(pid, revealed);

        // "关闭到托盘"和"最小化"是两回事：
        //   · 最小化：窗口还是 WS_VISIBLE、只是 IsIconic，外部 ShowWindow(SW_RESTORE) 能正确恢复；
        //   · 关闭到托盘：应用自己 hide 了窗口，它的状态机仍认为"我在托盘里"，外部 ShowWindow
        //     只让它"看得见"、应用不接管输入（Qt / Electron 都一样）。
        // 托盘态靠应用自己恢复最可靠：再启动一次它自己，单实例机制会把请求转给已运行实例
        // （实测 DeepSeek Harness 靠这条才彻底好用）。这里启动后直接返回：再走 ShowWindow
        // 只会对着隐藏窗口做无用功，真正接管输入的仍是应用自己的恢复逻辑。
        bool targetWasVisible = IsWindowVisible(target);
        if (!targetWasVisible && !IsIconic(target))
        {
            // 托盘态唯一真正有效的恢复路径：再启动一次它自己，让应用的单实例机制去恢复
            // （Win32 的 ShowWindow 只让窗口"看得见"，内部状态还停在托盘里，点上去没反应）。
            Log.Info($"pid {pid}: main window is hidden to tray, asking the app to restore itself");
            RelaunchToRestore(pid);
            return true;        }
        // 必须用**同步** ShowWindow：ShowWindowAsync 投递完就返回，紧接着的可见性检查会读到旧状态，
        // 于是这条路径每次都被判成 "refused to show"（实测 DeepSeek Harness 必现），
        // 而 Activate 看到失败就直接 return，连 ForceForeground 都不走。
        ShowWindow(target, SW_RESTORE);
        if (!IsWindowVisible(target)) ShowWindow(target, 5);   // SW_SHOW
        if (!IsWindowVisible(target))
            SetWindowPos(target, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | 0x0040 /* SWP_SHOWWINDOW */);
        // 被 disable 的窗口是"看得见、点不动"的另一种来源：应用缩到托盘时把自己的窗口禁用了，
        // 外部 ShowWindow 不会解开它。
        if (!IsWindowEnabled(target))
        {
            EnableWindow(target, true);
            Log.Info($"Surfaced hwnd {target}: it was disabled, re-enabled it");
        }

        if (IsWindowVisible(target) && !IsIconic(target))
        {
            ForceForeground(target);
            ConfirmForeground(target, System.Threading.Volatile.Read(ref _activateGeneration));
        }

        // 提权进程（UIPI）会无视我们的 ShowWindow：确认一下有没有真的显示出来，把结论写进日志。
        bool shown = IsWindowVisible(target) && !IsIconic(target);
        if (shown)
        {
            Log.Info($"Surfaced hwnd {target} of pid {pid} ({revealed.Count} hidden window(s) seen)");
            return true;
        }

        // 不要一律甩锅给 UIPI：先看是不是真的权限更高（打不开进程句柄），否则就是窗口自己不肯显示。
        string reason = "the window refused to show (ShowWindow had no effect)";
        try
        {
            using var probe = System.Diagnostics.Process.GetProcessById((int)pid);
            _ = probe.Handle;   // 能拿到句柄 = 不是 UIPI 拦截
        }
        catch (Exception)
        {
            reason = "the process runs at a higher integrity level (UIPI blocks us)";
        }
        Log.Info($"Cannot surface pid {pid}: {reason}");
        return false;   // 没显示出任何窗口：让调用方继续按原句柄走完整激活
    }


    /// <summary>
    /// 自愈：把卡住不走的"任务切换遮罩"收掉。
    /// 该遮罩是 explorer 的 <c>XamlExplorerHostIslandWindow</c>（标题"任务切换"），
    /// 它一旦卡在最前面，其它应用的**内容区**就收不到点击（窗口框架仍可拖动），
    /// 用户感知就是"这个软件无响应"。用户自己按 Alt+Tab 时它本来就该在，所以只在
    /// 没有按住 Alt、它自己占着前台、且已经持续可见一段时间时才动手。
    /// </summary>
    public static bool RepairStuckTaskSwitcher(IntPtr overlay, long visibleSinceTicks)
    {
        if (overlay == IntPtr.Zero || visibleSinceTicks == 0) return false;
        if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0) return false;           // 用户自己在切换
        if (GetForegroundWindow() != overlay) return false;                    // 前台不是遮罩：绝不发键
        if (Environment.TickCount64 - visibleSinceTicks < 1500) return false;  // 刚出现，可能是正常的
        // 先向遮罩定向发 Esc；它不吃再补一次全局 Esc（此时前台仍是它，不会落到别的应用上）。
        PostMessage(overlay, WM_KEYDOWN, (IntPtr)VK_ESCAPE, IntPtr.Zero);
        PostMessage(overlay, WM_KEYUP, (IntPtr)VK_ESCAPE, IntPtr.Zero);
        System.Threading.Thread.Sleep(35);
        if (GetForegroundWindow() == overlay)
        {
            keybd_event(VK_ESCAPE, 0, 0, UIntPtr.Zero);
            keybd_event(VK_ESCAPE, 0, 2, UIntPtr.Zero);
        }
        Log.Info("Repaired a stuck task-switch overlay (content clicks were being swallowed)");
        return true;
    }

    const byte VK_MENU = 0x12, VK_ESCAPE = 0x1B;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;

    /// <summary>
    /// 收掉 explorer 的"任务切换"遮罩（<c>XamlExplorerHostIslandWindow</c>，标题"任务切换"，铺满工作区）。
    /// 它在最前面时，别的窗口的内容区收不到点击 —— 用户会说"窗口出来了但没反应"。
    /// 优先向它自己 PostMessage 一个 ESC（定向、不影响其他输入）；不奏效再发一次全局 ESC
    /// （<see cref="RepairStuckTaskSwitcher"/> 用的也是这招）。空标题的同类窗口是任务栏宿主，不能碰。
    /// </summary>
    static void DismissTaskSwitcherOverlay()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return;
        if (!GetClassName(foreground).Equals("XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase)) return;
        if (GetWindowTextLength(foreground) == 0) return;

        PostMessage(foreground, WM_KEYDOWN, (IntPtr)VK_ESCAPE, IntPtr.Zero);
        PostMessage(foreground, WM_KEYUP, (IntPtr)VK_ESCAPE, IntPtr.Zero);
        if (GetForegroundWindow() == foreground)
        {
            keybd_event(VK_ESCAPE, 0, 0, UIntPtr.Zero);
            keybd_event(VK_ESCAPE, 0, 2, UIntPtr.Zero);
        }
        Log.Info($"Dismissed the task-switch overlay (hwnd {foreground}) before activating");
    }

    /// <summary>Asks the window to close, exactly like its close button.</summary>
    public static void Close(IntPtr hwnd) => PostMessage(hwnd, WM_SYSCOMMAND, SC_CLOSE, IntPtr.Zero);
}

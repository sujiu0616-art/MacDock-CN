using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// Finds Explorer's own native taskbar window. This class only reads the shell state: MacDock
/// never hides, moves or restores the taskbar. The lookup is used to wait for Explorer at sign-in,
/// to re-register the Dock's app bar after an Explorer restart, and to yield when the native
/// taskbar occupies the same screen edge as the Dock.
/// </summary>
internal static class TaskbarState
{
    const string PrimaryClass = "Shell_TrayWnd";

    /// <summary>The Explorer process that owns the taskbar, or 0 while there is none.</summary>
    public static uint ExplorerProcessId()
    {
        var tray = FindExplorerTray();
        if (tray == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(tray, out uint pid);
        return pid;
    }

    /// <summary>Explorer's own taskbar. Other processes may own a window with the same class, so check the owner.</summary>
    public static IntPtr FindExplorerTray()
    {
        // Asked on every heartbeat while the Dock is shown: reuse the last answer while that window lives.
        if (_lastTray is { } last && IsWindow(last.Hwnd) && GetClassName(last.Hwnd) == PrimaryClass
            && GetWindowThreadProcessId(last.Hwnd, out uint lastPid) != 0 && lastPid == last.Pid)
            return last.Hwnd;

        var hwnd = IntPtr.Zero;
        while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, PrimaryClass, null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (IsExplorer(pid))
            {
                _lastTray = new FoundTray(hwnd, pid);
                return hwnd;
            }
        }
        _lastTray = null;
        return IntPtr.Zero;
    }

    sealed record FoundTray(IntPtr Hwnd, uint Pid);
    static volatile FoundTray? _lastTray;

    static bool IsExplorer(uint pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}

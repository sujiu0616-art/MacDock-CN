using System.Runtime.InteropServices;
using MacDock.Core;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Interop;

/// <summary>
/// Registers the dock as a shell app bar, so maximized windows stop above it (like the macOS Dock)
/// and the shell tells us about taskbar moves and full-screen apps.
/// </summary>
internal sealed class AppBar : IDisposable
{
    readonly IntPtr _hwnd;
    bool _registered;
    RECT _lastRect;
    uint _lastEdge;
    bool _hasLastRect;

    public AppBar(IntPtr hwnd)
    {
        _hwnd = hwnd;
        CallbackMessage = RegisterWindowMessage("MacDock.AppBarMessage");
    }

    public uint CallbackMessage { get; }

    public void Register()
    {
        if (_registered) return;
        var data = NewData();
        _registered = SHAppBarMessage(ABM_NEW, ref data) != UIntPtr.Zero;
        _hasLastRect = false;
    }

    /// <summary>Explorer restarted: our registration is gone, register again.</summary>
    public void Reregister()
    {
        _registered = false;
        Register();
    }

    /// <summary>Moving to another monitor: drop the old reservation entirely before taking the new one.</summary>
    public void Reset()
    {
        Dispose();
        Register();
    }

    /// <summary>After sleep, unlock or display changes, send the position again even if it looks unchanged.</summary>
    public void ForgetPosition() => _hasLastRect = false;

    /// <summary>
    /// Reserves <paramref name="thickness"/> pixels along the top or bottom edge of <paramref name="monitor"/>
    /// (0 = reserve nothing, used by auto-hide) and returns the rectangle the shell granted.
    /// 直接按显示器边界要位置，不采信 Explorer 按任务栏预留推回来的坐标。
    /// </summary>
    public RECT SetPosition(RECT monitor, int thickness, bool top = true)
    {
        var data = NewData();
        data.uEdge = top ? ABE_TOP : ABE_BOTTOM;
        data.rc = monitor;
        if (top) data.rc.Bottom = data.rc.Top + thickness;
        else data.rc.Top = data.rc.Bottom - thickness;
        if (!_registered) return data.rc;
        // Skip SETPOS when nothing changed: it would ping every other app bar and could loop.
        if (_hasLastRect && data.rc.Equals(_lastRect) && _lastEdge == data.uEdge) return data.rc;

        SHAppBarMessage(ABM_SETPOS, ref data);
        data.rc = monitor;
        if (top) data.rc.Bottom = data.rc.Top + thickness;
        else data.rc.Top = data.rc.Bottom - thickness;
        _lastRect = data.rc;
        _lastEdge = data.uEdge;
        _hasLastRect = true;
        return data.rc;
    }

    public void NotifyWindowPosChanged()
    {
        if (!_registered) return;
        var data = NewData();
        SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref data);
    }

    public void Dispose()
    {
        if (!_registered) return;
        var data = NewData();
        SHAppBarMessage(ABM_REMOVE, ref data);
        _registered = false;
    }

    APPBARDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = CallbackMessage,
    };
}

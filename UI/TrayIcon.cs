using MacDock.Core;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// 通知区域（系统托盘）里的 MacDock 图标：左键打开设置，右键菜单里有设置和打游戏勿扰开关。
/// 只放自己的一个图标（不转发其它程序的托盘图标），Shell_NotifyIcon 回调消息进 Dock 窗口 WndProc。
/// 图标直接用随输出发布的 MacDock.ico（含按 DPI 需要的 16–48 多帧），不再单独维护月亮图标。
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    /// <summary>回调消息（WM_APP + 20）：DockWindow 的 WndProc 在这里接点击。lParam = 鼠标消息，wParam = 图标 id。</summary>
    public const int CallbackMessage = 0x8000 + 20;

    const uint IconId = 1;

    readonly IntPtr _hwnd;
    IntPtr _icon;
    int _iconSize;
    bool _added;

    public TrayIcon(IntPtr hwnd) => _hwnd = hwnd;

    /// <summary>创建/刷新托盘图标与提示文字。重复调用无副作用。</summary>
    public void Update(string tip)
    {
        int size = IconPixels();
        IntPtr next = Load("MacDock.ico", size);
        if (_added && _icon != IntPtr.Zero && _iconSize == size && next != IntPtr.Zero)
        {
            // 图标帧和尺寸都没变，只更新提示文字。
            DestroyIcon(next);
            var tipData = new NOTIFYICONDATA
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = IconId,
                uFlags = NIF_TIP,
                szTip = tip.Length > 100 ? tip[..100] : tip,
            };
            Shell_NotifyIcon(NIM_MODIFY, ref tipData);
            return;
        }

        _iconSize = size;
        var data = new NOTIFYICONDATA
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = CallbackMessage,
            hIcon = next == IntPtr.Zero ? _icon : next,
            szTip = tip.Length > 100 ? tip[..100] : tip,   // szTip 是 128 个字符，留点余量
        };

        if (!_added)
        {
            _added = Shell_NotifyIcon(NIM_ADD, ref data);
            if (!_added)
            {
                Log.Info("Tray: Shell_NotifyIcon(NIM_ADD) failed");
                if (next != IntPtr.Zero) DestroyIcon(next);
                return;
            }
        }
        else if (!Shell_NotifyIcon(NIM_MODIFY, ref data))
        {
            // Explorer restarted: NIM_MODIFY fails on a stale registration, re-add it.
            _added = Shell_NotifyIcon(NIM_ADD, ref data);
            if (!_added) Log.Info("Tray: Shell_NotifyIcon re-add failed");
        }

        // 换下来的旧图标要自己释放（LoadImage 的每个句柄都得 DestroyIcon）。
        if (next != IntPtr.Zero && _icon != IntPtr.Zero) DestroyIcon(_icon);
        if (next != IntPtr.Zero) _icon = next;
    }

    /// <summary>Explorer 重启后广播 TaskbarCreated：重新注册图标（否则托盘图标会消失直到重启 MacDock）。</summary>
    public void Readd()
    {
        _added = false;
        Update(AppInfo.Name);
    }

    /// <summary>
    /// 托盘图标在任务栏上的实际像素边长。以前 LoadImage(0,0) 拿的是 SM_CXICON=32 的帧，
    /// Explorer 再缩到 24（150% DPI）显示 —— 重新采样一遍就糊了。按 DPI 精确取，1:1 不做缩放。
    /// </summary>
    int IconPixels()
    {
        uint dpi = GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;
        int size = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        return size > 0 ? size : 16;
    }

    static IntPtr Load(string file, int size)
    {
        string path = Path.Combine(AppContext.BaseDirectory, file);
        if (!File.Exists(path))
        {
            Log.Info($"Tray: missing icon {path}");
            return IntPtr.Zero;
        }
        // cx/cy 给实际尺寸：ico 里有对应帧就用它（16/20/24/28/32/36/40…），不缩放
        IntPtr icon = LoadImage(IntPtr.Zero, path, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (icon == IntPtr.Zero) icon = LoadImage(IntPtr.Zero, path, IMAGE_ICON, 0, 0, LR_LOADFROMFILE);
        return icon;
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = IconId,
            };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
    }
}

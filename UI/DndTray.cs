using MacDock.Core;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// 通知区域（系统托盘）里的"打游戏勿扰"指示：常驻一个图标，月亮是紫的 = 勿扰开着，灰的 = 关着；
/// 左键/右键点一下切换。用户不用去翻右键菜单也知道现在是什么状态。
///
/// 为什么不挂 ManagedShell 的托盘宿主：那是给别的程序转发图标用的（菜单栏时代的东西），
/// 我们只要一个自己的图标，<c>Shell_NotifyIcon</c> 就够，回调消息直接进 Dock 窗口的 WndProc。
///
/// 两张图标由 <c>app\tools\make-tray-icons.ps1</c> 生成，随输出目录发布。
/// </summary>
internal sealed class DndTray : IDisposable
{
    /// <summary>回调消息（WM_APP + 20）：DockWindow 的 WndProc 在这里接点击。lParam = 鼠标消息，wParam = 图标 id。</summary>
    public const int CallbackMessage = 0x8000 + 20;

    const uint IconId = 1;

    readonly IntPtr _hwnd;
    IntPtr _icon;
    int _iconSize;
    bool _added;
    bool _lastState;
    bool _hasState;

    public DndTray(IntPtr hwnd) => _hwnd = hwnd;

    /// <summary>按当前状态刷新图标与提示文字。重复调用无副作用（状态和图标尺寸都没变就直接返回）。</summary>
    public void Update(bool on, string tip)
    {
        int size = IconPixels();
        if (_hasState && _lastState == on && _added && _iconSize == size) return;
        _lastState = on;
        _hasState = true;
        _iconSize = size;

        IntPtr next = Load(on ? "MacDockDndOn.ico" : "MacDockDndOff.ico", size);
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
        else
        {
            if (!Shell_NotifyIcon(NIM_MODIFY, ref data)) Log.Info("Tray: Shell_NotifyIcon(NIM_MODIFY) failed");
        }

        // 换下来的旧图标要自己释放（LoadImage 的每个句柄都得 DestroyIcon）。
        if (next != IntPtr.Zero && _icon != IntPtr.Zero) DestroyIcon(_icon);
        if (next != IntPtr.Zero) _icon = next;
    }

    /// <summary>只改提示文字（状态没变时用它，不必重载图标）。</summary>
    public void UpdateTip(string tip)
    {
        if (!_added) return;
        var data = new NOTIFYICONDATA
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = NIF_TIP,
            szTip = tip.Length > 100 ? tip[..100] : tip,
        };
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>
    /// 托盘图标在任务栏上的实际像素边长。以前 <c>LoadImage(0,0)</c> 拿的是 SM_CXICON=32 的帧，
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

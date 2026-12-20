using System.Runtime.InteropServices;
using System.Windows.Threading;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// 读"玻璃底下那块屏幕"的像素，交给 <see cref="GlassMaterial"/>（液态玻璃副本的原始画面，也是背后动没动的探测）。
///
/// 怎么读到玻璃底下的原始内容：普通截屏（屏幕 DC 的 BitBlt）在 DWM 时代会把我们自己的窗口一起拍进去
/// （2026-12-18 实测），所以读之前先给**本进程所有看得见且与截取区域相交的顶层窗口**挂
/// <c>WDA_EXCLUDEFROMCAPTURE</c>：被挂上的窗口只从**截屏**里消失、露出背后的内容，显示器上照样显示。
/// BitBlt 读屏幕 DC 会立刻按当前 affinity 取到不含它们的内容（2026-12-20 实测，不必再等一帧），
/// 所以先 DwmFlush 同步到一帧刚过，再做“挂上 → BitBlt → 立刻摘掉”，比先挂上再 DwmFlush 少强制一帧缺窗口。
/// 代价：全宽 BitBlt 实测仍要 8–13ms，录屏采样仍可能撞进排除窗口（已知录屏闪帧限制，未完全解决）。
/// 这个归属只能在窗口自己的进程里设（跨进程会被拒）。**探测**背后动没动用不排他的普通截屏；
/// 排他截屏只在要换副本/背后在动的时候做（2026-12-19 用户定案：动态也走液态玻璃这一层）。
/// </summary>
internal static class BackdropSample
{
    const uint WDA_NONE = 0x0, WDA_EXCLUDEFROMCAPTURE = 0x11;

    /// <summary>剔窗口 → 等一帧 → 读 → 摘掉，必须整段独占：两枪交错的话，前一枪的"摘掉"会把后一枪的窗口放回截屏里。</summary>
    static readonly object GrabLock = new();

    /// <summary>
    /// 把一块屏幕截进 <paramref name="buffer"/>（BGRA，自上而下，要装得下 w*h*4 字节）。
    /// <paramref name="excludeOwn"/> 为 true：这一帧把本进程的窗口从截屏里剔掉，读到玻璃底下的原始内容；
    /// false：普通截屏，什么都不碰，随时可以在后台线程上做。
    /// </summary>
    public static bool CapturePixels(RECT r, bool excludeOwn, byte[] buffer)
    {
        lock (GrabLock) return Grab(r, excludeOwn, buffer);
    }

    static bool Grab(RECT r, bool excludeOwn, byte[] pixels)
    {
        var excluded = new List<IntPtr>();
        IntPtr screen = IntPtr.Zero, memory = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero, bits = IntPtr.Zero;
        bool restored = false;
        try
        {
            int w = r.Width, hgt = r.Height;
            if (w < 1 || hgt < 1) return false;
            if (pixels.Length < (long)w * hgt * 4) return false;
            screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return false;
            memory = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -hgt;   // 自上而下
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bitmap = CreateDIBSection(memory, ref bmi, 0, out bits, IntPtr.Zero, 0);
            if (memory == IntPtr.Zero || bitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;
            old = SelectObject(memory, bitmap);

            if (excludeOwn)
            {
                // 先等一帧过去，再把窗口从截屏里剔掉：BitBlt 读屏幕 DC 会立刻按当前 affinity 取到底下内容
                // （2026-12-20 实测，不必再等一帧），比在剔掉之后 DwmFlush 少强制呈现一帧缺窗口的画面；
                // 但全宽 BitBlt 本身 8–13ms，录屏仍可能撞进排除窗口，需后续方案彻底解决。
                DwmFlush();
                uint pid = (uint)Environment.ProcessId;
                EnumWindows((h, _) =>
                {
                    if (GetWindowThreadProcessId(h, out uint p) != 0 && p == pid && IsWindowVisible(h)
                        && Intersects(h, r) && SetWindowDisplayAffinity(h, WDA_EXCLUDEFROMCAPTURE))
                        excluded.Add(h);
                    return true;
                }, IntPtr.Zero);
            }
            if (!BitBlt(memory, 0, 0, w, hgt, screen, r.Left, r.Top, SRCCOPY)) return false;
            GdiFlush();
            RestoreExcluded(excluded);
            restored = true;
            Marshal.Copy(bits, pixels, 0, w * hgt * 4);
            return true;
        }
        finally
        {
            if (!restored) RestoreExcluded(excluded);
            if (old != IntPtr.Zero && memory != IntPtr.Zero) SelectObject(memory, old);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }
    }

    static bool Intersects(IntPtr h, RECT r) =>
        GetWindowRect(h, out var wr) && wr.Left < r.Right && wr.Right > r.Left && wr.Top < r.Bottom && wr.Bottom > r.Top;

    static void RestoreExcluded(List<IntPtr> excluded)
    {
        foreach (IntPtr h in excluded) SetWindowDisplayAffinity(h, WDA_NONE);
        excluded.Clear();
    }

    const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint c0, c1, c2, c3; }

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
}

/// <summary>
/// "玻璃背后的东西可能变了"的通知：前台切换、窗口开/关/移动/缩放/ cloak、最小化还原。
/// 钩子里只做合并（LOCATIONCHANGE 每秒上千条），260ms 内最多触发一次 <see cref="Changed"/>。
/// 订阅方拿它把 <see cref="GlassMaterial"/>的探测提前到马上做一次（静止时探测是低频的，全靠这个叫醒）。
/// </summary>
internal static class BackdropWatch
{
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    const uint EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    const int OBJID_WINDOW = 0;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void WinEventProc(IntPtr hook, uint eventId, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback, uint processId, uint threadId, uint flags);

    static WinEventProc? _proc;                 // 托管委托要活着：原生代码回调它
    static DispatcherTimer? _coalesce;

    /// <summary>背后可能换了一帧（切前台、窗口开关、最小化还原、被遮挡/露出）：已在 260ms 内合并。必须在 UI 线程上订阅。</summary>
    public static event Action? Changed;

    /// <summary>有顶层窗口被移动或缩放（可能正从玻璃背后经过）：同样合并。必须在 UI 线程上订阅。</summary>
    public static event Action? Moved;

    static bool _moved, _discrete;

    public static void Start()
    {
        if (_proc is not null) return;
        _proc = OnEvent;
        foreach (var (min, max) in new[]
                 {
                     (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND),
                     (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
                     (EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE),
                     (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
                     (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
                 })
            SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _coalesce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(260) };
        _coalesce.Tick += (_, _) =>
        {
            _coalesce.Stop();
            bool discrete = _discrete, moved = _moved;
            _discrete = _moved = false;
            if (discrete) Changed?.Invoke();
            if (moved) Moved?.Invoke();
        };
    }

    static void OnEvent(IntPtr hook, uint eventId, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            // 尺寸变化事件连控件的子对象也会发，只认顶层窗口自己。
            if (eventId == EVENT_OBJECT_LOCATIONCHANGE)
            {
                if (idObject != OBJID_WINDOW || idChild != 0) return;
                _moved = true;
            }
            else _discrete = true;
            if (_coalesce is { IsEnabled: false }) _coalesce.Start();
        }
        catch (Exception) { /* 钩子里不许抛 */ }
    }
}

/// <summary>
/// 自适应档位的过渡：第一个读数直接落位（玻璃刚出现时不该看见它从默认档漂过去），之后的变化
/// 每 24ms 走一档（满量程 12 档约 0.29s）—— Apple 的说法是"constantly, subtly changing"。
/// </summary>
internal sealed class TintFader
{
    readonly Action<int> _apply;
    readonly DispatcherTimer _timer;
    int _level;
    int _target = -1;

    public TintFader(Action<int> apply)
    {
        _apply = apply;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(24) };
        _timer.Tick += (_, _) => Step();
    }

    public int Level => _level;

    public void MoveTo(int level)
    {
        level = Math.Clamp(level, 0, GlassStyle.TintSteps);
        if (_target < 0)
        {
            _target = _level = level;
            _apply(level);
            return;
        }
        if (level == _target) return;
        _target = level;
        if (!_timer.IsEnabled) _timer.Start();
    }

    void Step()
    {
        if (_level == _target) { _timer.Stop(); return; }
        _level += Math.Sign(_target - _level);
        _apply(_level);
        if (_level == _target) _timer.Stop();
    }
}

using System.Runtime.InteropServices;

namespace MacDock.Interop;

internal static partial class NativeMethods
{
    public const uint ABE_TOP = 1;
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    public const int WM_WINDOWPOSCHANGING = 0x0046;
}

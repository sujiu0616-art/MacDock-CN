using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>The dock's Start item: opens the Start menu (click) or the Win+X menu (right click).</summary>
internal static class StartMenu
{
    public const string Target = "gravitone:start";
    const byte VK_X = 0x58;

    static readonly HashSet<string> StartProcesses =
        new(StringComparer.OrdinalIgnoreCase) { "StartMenuExperienceHost", "SearchHost", "SearchApp" };

    static readonly BitmapSource?[] _icons = new BitmapSource?[2];

    // "windock:start" is what configurations written before the product got its name contain.
    public static bool IsTarget(string target) =>
        string.Equals(target, Target, StringComparison.OrdinalIgnoreCase) || string.Equals(target, "windock:start", StringComparison.OrdinalIgnoreCase);

    public static DockItemConfig CreateConfig() => new() { Name = "Start", Target = Target };

    /// <summary>Dock 里那个启动台的图标：左键开启动台，所以画成 macOS 的启动台样子，不是 Windows 徽标。描边跟主题走，深浅各缓存一张。</summary>
    public static BitmapSource Icon
    {
        get
        {
            bool dark = Theme.IsDark;
            return _icons[dark ? 1 : 0] ??= IconArt.Launchpad(dark);
        }
    }

    /// <summary>Opens Start, or closes it when open, exactly like the Windows key.</summary>
    public static void Toggle() => PressKeys(VK_LWIN);

    /// <summary>The menu Windows shows on a right click of its own Start button.</summary>
    public static void ShowQuickLinkMenu() => PressKeys(VK_LWIN, VK_X);

    /// <summary>True when Start (or search, which opens in its place) is the window in front.</summary>
    public static bool IsOpen(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero) return false;
        GetWindowThreadProcessId(foreground, out uint pid);
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return StartProcesses.Contains(process.ProcessName);
        }
        catch (Exception)
        {
            return false;
        }
    }

    static void PressKeys(params byte[] keys)
    {
        foreach (var key in keys) keybd_event(key, 0, 0, UIntPtr.Zero);
        for (int i = keys.Length - 1; i >= 0; i--) keybd_event(keys[i], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }
}
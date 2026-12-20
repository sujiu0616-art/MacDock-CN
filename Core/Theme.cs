using Microsoft.Win32;

namespace MacDock.Core;

internal static class Theme
{
    static bool _systemDark = true;
    static bool? _override;

    /// <summary>设置里的外观模式：system（默认，跟随 Windows）/ light / dark。</summary>
    public static string Mode { get; private set; } = "system";

    /// <summary>当前生效的外观（显式深/浅色优先，否则跟随 Windows 的 taskbar 颜色模式）。</summary>
    public static bool IsDark => _override ?? _systemDark;

    public static void SetMode(string? mode)
    {
        Mode = DockSettings.NormalizeTheme(mode);
        _override = Mode == "dark" ? true : Mode == "light" ? false : null;
    }

    /// <summary>重新读取 Windows 的系统颜色模式（不影响显式 light/dark 设置）。</summary>
    public static void Refresh()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            _systemDark = key?.GetValue("SystemUsesLightTheme") is not int light || light == 0;
        }
        catch (Exception)
        {
            _systemDark = true;
        }
    }
}

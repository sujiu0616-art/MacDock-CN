using System.Diagnostics;
using System.Text;

namespace MacDock.Core;

/// <summary>
/// 系统级通知（右下角弹出并留在通知中心）。
///
/// 为什么走 WinRT Toast 而不是自己画浮层：用户要的是"系统级"——能进通知中心、受 Windows 通知设置管；
/// 而 Dock 在游戏全屏时是 SW_HIDE 的，自己画的浮层反倒弹不出来。
///
/// 为什么不直接调 WinRT：本工程是 <c>net9.0-windows</c>，没有 CsWinRT 投影；改 TFM 会连带
/// <c>tools\*.ps1</c> 里写死的 <c>bin\Debug\net9.0-windows\</c> 与发布目录一整套。这里用一条
/// <c>-EncodedCommand</c> 的 PowerShell 子进程发（切换勿扰是低频动作，起一个进程无感）。
///
/// 图标也交给那条脚本：Toast 只认 png/jpg（给 .ico 或 exe 路径就是空白），而 ico 里是 PNG 帧，
/// System.Drawing 解出来是彩色噪点、WPF 的 IconBitmapDecoder 才对 —— 但那套在无 Application 的
/// 命令行进程里跑会直接崩（0x40000015），放在脚本里就没有这个问题。转换结果缓存在数据目录的
/// <c>notify-icon.png</c>（默认 <c>%APPDATA%\MacDock</c>，可用 <c>MACDOCK_HOME</c> 改，见 <see cref="AppPaths"/>），ico 变新才重做。
/// </summary>
internal static class DndNotifier
{
    /// <summary>通知的应用身份（AppUserModelId）。写作注册表项 <c>HKCU\Software\Classes\AppUserModelId\…</c>。</summary>
    const string AppId = "MacDock.Desktop";

    /// <summary>最近一次发送失败的原因（<c>--toast-test</c> 与日志都用它，成功时为 null）。</summary>
    public static string? LastError { get; private set; }

    /// <summary>
    /// 启动时登记应用身份，让"设置 → 通知"里显示成 MacDock 而不是 Windows PowerShell。
    /// 图片那一项（IconUri）由 <see cref="Show"/> 的脚本补，这里只保证有身份、幂等。
    /// </summary>
    public static void EnsureRegistered()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId);
            key?.SetValue("DisplayName", AppInfo.Name);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Registering the notification identity");
        }
    }

    /// <summary>弹一条通知。永不抛异常：通知失败不该影响勿扰开关本身。</summary>
    public static void Show(string title, string body)
    {
        try
        {
            // 卡片上只留左上角那个身份小图标（AUMID 的 IconUri），不放大图：
            // appLogoOverride 会在正文中间再塞一个几十像素的圆图标，一句状态提示用不着。
            string xml = "<toast><visual><binding template=\"ToastGeneric\">"
                         + "<text>" + Xml(title) + "</text>"
                         + "<text>" + Xml(body) + "</text>"
                         + "</binding></visual></toast>";

            string exe = Environment.ProcessPath ?? "";
            string script =
                "$ErrorActionPreference='Stop';"
                + "$exe='" + Ps(exe) + "';"
                + "$ico=Join-Path (Split-Path $exe -Parent) 'MacDock.ico';"
                // 变量名不能叫 $home：PowerShell 里它是只读自动变量，赋值直接抛，
                // 而脚本带 $ErrorActionPreference='Stop'，整条通知就静默不发了（2026-11-28 踩过）。
                + "$mdhome='" + Ps(AppPaths.Home) + "';"
                + "if(-not(Test-Path $mdhome)){New-Item -ItemType Directory -Path $mdhome -Force|Out-Null};"
                + "$png=Join-Path $mdhome 'notify-icon.png';"
                + "if((Test-Path $ico)-and((-not(Test-Path $png))-or((Get-Item $png).LastWriteTimeUtc-lt(Get-Item $ico).LastWriteTimeUtc))){"
                + "Add-Type -AssemblyName PresentationCore,WindowsBase;"
                + "$d=New-Object System.Windows.Media.Imaging.IconBitmapDecoder((New-Object Uri($ico)),"
                + "[System.Windows.Media.Imaging.BitmapCreateOptions]::None,[System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad);"
                + "$b=$d.Frames|Sort-Object PixelWidth -Descending|Select-Object -First 1;"
                + "$e=New-Object System.Windows.Media.Imaging.PngBitmapEncoder;$e.Frames.Add($b);"
                + "$f=[IO.File]::Create($png);$e.Save($f);$f.Close()};"
                + "$k='HKCU:\\Software\\Classes\\AppUserModelId\\" + AppId + "';"
                + "New-Item -Path $k -Force|Out-Null;"
                + "Set-ItemProperty -Path $k -Name DisplayName -Value '" + Ps(AppInfo.Name) + "';"
                + "if(Test-Path $png){Set-ItemProperty -Path $k -Name IconUri -Value ([uri]$png).AbsoluteUri};"
                + "[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]|Out-Null;"
                + "[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime]|Out-Null;"
                + "$x=New-Object Windows.Data.Xml.Dom.XmlDocument;"
                + "$x.LoadXml('" + Ps(xml) + "');"
                + "$t=New-Object Windows.UI.Notifications.ToastNotification $x;"
                + "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('" + AppId + "').Show($t)";

            var psi = new ProcessStartInfo(PowerShellPath())
            {
                Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand "
                            + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(psi);
            LastError = null;
            Log.Info($"Toast: {title} — {body}");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Error(ex, "Showing a notification");
        }
    }

    static string PowerShellPath()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string full = Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(full) ? full : "powershell.exe";
    }

    /// <summary>PowerShell 单引号字符串里只要成对写单引号，其余原样。</summary>
    static string Ps(string text) => text.Replace("'", "''");

    /// <summary>XML 文本节点里的三个字符必须转义，否则 LoadXml 直接抛。</summary>
    static string Xml(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}

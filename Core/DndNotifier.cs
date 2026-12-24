using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MacDock.Core;

/// <summary>
/// 系统级通知（右下角弹出并留在通知中心）。
///
/// 直接在进程内调 WinRT <see cref="ToastNotificationManager"/>：不再为每条通知起一个
/// PowerShell 子进程去加载 WPF 转 ico（起子进程容易被安全软件按行为拦截，实机多次 Win32Exception(5) 拒绝访问）。
///
/// 卡片左上角的小图标来自随程序嵌入的 <c>MacDock.ToastIcon.png</c>（构建期由 MacDock.ico 预生成）：
/// 运行时只做原字节落盘，因此连没有 WPF Application 的 <c>--toast-test</c> 命令行进程也绝不会触发 WPF 解码崩溃。
/// 只有在极端精简系统上 WinRT 类型/投影本身不存在时，才按 5 分钟节流的频率回退一次旧的 PowerShell 通道。
/// </summary>
internal static class DndNotifier
{
    const string AppId = "MacDock.Desktop";
    const string IconResourceName = "MacDock.ToastIcon.png";
    const long PsFallbackIntervalMs = 5 * 60 * 1000;

    static readonly object Gate = new();
    static bool _registered;

    /// <summary>最近一次发送失败的原因（<c>--toast-test</c> 与日志都用它，成功时为 null）。</summary>
    public static string? LastError { get; private set; }

    static long _lastPsFallbackTicks;

    /// <summary>登记应用身份并把预生成的 PNG 图标落到数据目录。幂等、永不抛异常。</summary>
    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            try
            {
                string png = EnsureToastPngFile();
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId);
                key?.SetValue("DisplayName", AppInfo.Name);
                if (png.Length > 0) key?.SetValue("IconUri", new Uri(png).AbsoluteUri);
                _registered = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Registering the notification identity");
            }
        }
    }

    /// <summary>确保数据目录里有最新版本的 notify-icon.png，返回其完整路径（失败返回空串）。</summary>
    static string EnsureToastPngFile()
    {
        string folder = AppPaths.Home;
        Directory.CreateDirectory(folder);
        string png = Path.Combine(folder, "notify-icon.png");

        Assembly asm = typeof(DndNotifier).Assembly;
        using (var resource = asm.GetManifestResourceStream(IconResourceName))
        {
            if (resource is null) return File.Exists(png) ? png : "";
            using var ms = new MemoryStream();
            resource.CopyTo(ms);
            byte[] bytes = ms.ToArray();

            bool upToDate = false;
            try
            {
                if (File.Exists(png))
                {
                    byte[] existing = File.ReadAllBytes(png);
                    upToDate = existing.AsSpan().SequenceEqual(bytes);
                }
            }
            catch { /* 读不了就重写一次 */ }

            if (!upToDate)
            {
                string tmp = Path.Combine(folder, $"notify-icon.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, png, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        // 顺手清理旧版脚本中断时可能留下的孤儿临时图标（超过 1 小时才碰，避免删到别的进程正在写的）。
        try
        {
            foreach (string orphan in Directory.GetFiles(folder, "notify-icon.*.tmp"))
            {
                try { if (File.GetLastWriteTimeUtc(orphan) < DateTime.UtcNow.AddHours(-1)) File.Delete(orphan); }
                catch { }
            }
        }
        catch { }

        return png;
    }

    /// <summary>弹一条通知。永不抛异常；只有真正交给系统 ToastNotifier 成功才返回 true。</summary>
    public static bool Show(string title, string body, int waitMs = 0)
    {
        try
        {
            if (!_registered) EnsureRegistered();
            string xml = BuildToastXml(title, body);
            var doc = new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc);
            var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
            notifier.Show(toast);

            LastError = null;
            Log.Info($"Toast: {title} — {body}");
            return true;
        }
        catch (Exception ex) when (IsWinRtUnavailable(ex))
        {
            Log.Error(ex, "WinRT toast unavailable; trying legacy PowerShell toast fallback");
            return ShowViaPowerShellFallback(title, body, waitMs);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Error(ex, "Showing a notification");
            return false;
        }
    }

    static bool IsWinRtUnavailable(Exception ex)
    {
        if (ex is TypeLoadException or FileNotFoundException or EntryPointNotFoundException or DllNotFoundException) return true;
        return ex is COMException com
            && (com.HResult == unchecked((int)0x80040154) || com.HResult == unchecked((int)0x80040155) || com.HResult == unchecked((int)0x8007007E));
    }

    /// <summary>构造 Toast XML：剔除 XML 1.0 非法字符（含代理对校验）并转义 &amp; &lt; &gt;。</summary>
    internal static string BuildToastXml(string title, string body) =>
        "<toast><visual><binding template=\"ToastGeneric\">"
        + "<text>" + Xml(CleanXmlText(title)) + "</text>"
        + "<text>" + Xml(CleanXmlText(body)) + "</text>"
        + "</binding></visual></toast>";

    static string CleanXmlText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                sb.Append(c).Append(text[i + 1]);
                i++;
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    static string Xml(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    static string Ps(string text) => text.Replace("'", "''");

    static string PowerShellPath()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string full = Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(full) ? full : "powershell.exe";
    }

    /// <summary>仅作极端系统 WinRT 缺失时的兜底；5 分钟内最多尝试一次，避免失败时反复起进程。</summary>
    static bool ShowViaPowerShellFallback(string title, string body, int waitMs)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPsFallbackTicks) < PsFallbackIntervalMs)
        {
            LastError = "WinRT toast unavailable and PowerShell fallback throttled";
            return false;
        }
        Interlocked.Exchange(ref _lastPsFallbackTicks, now);

        try
        {
            string xml = BuildToastXml(title, body);
            string png = Path.Combine(AppPaths.Home, "notify-icon.png");
            string script =
                "$ErrorActionPreference='Stop';"
                + "$k='HKCU:\\Software\\Classes\\AppUserModelId\\" + AppId + "';"
                + "New-Item -Path $k -Force|Out-Null;"
                + "Set-ItemProperty -Path $k -Name DisplayName -Value '" + Ps(AppInfo.Name) + "';"
                + "if(Test-Path '" + Ps(png) + "'){Set-ItemProperty -Path $k -Name IconUri -Value ([uri]'" + Ps(png) + "').AbsoluteUri};"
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
                RedirectStandardError = waitMs > 0,
            };
            using var process = Process.Start(psi);
            if (process is null)
            {
                LastError = "PowerShell did not start";
                return false;
            }
            if (waitMs > 0)
            {
                if (!process.WaitForExit(waitMs))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    LastError = $"the fallback script did not finish within {waitMs}ms";
                    return false;
                }
                string stderr = process.StandardError.ReadToEnd().Trim();
                if (process.ExitCode != 0)
                {
                    LastError = stderr.Length > 0 ? stderr : $"PowerShell exited with {process.ExitCode}";
                    return false;
                }
            }
            LastError = null;
            Log.Info($"Toast (PowerShell fallback): {title}");
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Error(ex, "Fallback notification");
            return false;
        }
    }
}

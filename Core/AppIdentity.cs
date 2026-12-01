using System.Runtime.InteropServices;
using System.Text;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>
/// What makes two windows / shortcuts "the same app", the way the taskbar groups them:
/// the AppUserModelID when there is one, otherwise the executable path.
/// </summary>
internal sealed record AppIdentity(string? Aumid, string? ExePath)
{
    public static readonly AppIdentity None = new(null, null);

    const string ExplorerAumid = "Microsoft.Windows.Explorer";

    public string? Key => Aumid ?? ExePath;

    public bool Matches(AppIdentity other)
    {
        // Two different AUMIDs are two different apps even when they share an exe
        // (e.g. a browser and a web app installed from it).
        if (Aumid is not null && other.Aumid is not null)
            return string.Equals(Aumid, other.Aumid, StringComparison.OrdinalIgnoreCase);
        return ExePath is not null && string.Equals(ExePath, other.ExePath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Identity of a dock target: a Store app, a shortcut or an executable.</summary>
    public static AppIdentity FromTarget(string target)
    {
        if (string.IsNullOrEmpty(target)) return None;
        // 解析 .lnk 要两次 shell COM 调用，而调用方经常是"每条应用 × 每个配置项"地比 ——
        // 启动台 83 条 × 22 个固定项 = 几千次，实测把图标加载拖到 6 秒。按 目标+文件时间 缓存一份。
        var key = target + "\u001f" + Stamp(target);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var identity = Resolve(target);
        Cache[key] = identity;
        return identity;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, AppIdentity> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>文件的最后写入时间（快捷方式被改指向后会变）；不是文件就是 0。</summary>
    static long Stamp(string target)
    {
        try
        {
            var path = Environment.ExpandEnvironmentVariables(target);
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    static AppIdentity Resolve(string target)
    {
        var t = Environment.ExpandEnvironmentVariables(target);
        if (t.StartsWith(ShellItems.AppsFolder, StringComparison.OrdinalIgnoreCase))
        {
            var aumid = NullIfEmpty(t[ShellItems.AppsFolder.Length..]);
            return new(aumid, NormalizePath(ShellItems.GetString(t, PKEY_Link_TargetParsingPath)));
        }
        // 裸 AUMID（PackageFamilyName!App）：拖动打包应用时 shell 给的就是这串。
        if (t.Contains('!') && !t.Contains('\\') && !t.Contains('/'))
            return new(t, null);
        if (t.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return new(ShellItems.GetString(t, PKEY_AppUserModel_ID),
                NormalizePath(ShellItems.GetString(t, PKEY_Link_TargetParsingPath)));
        }
        return t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new(null, NormalizePath(t)) : None;
    }

    /// <summary>Identity of a top-level window.</summary>
    public static AppIdentity FromWindow(IntPtr hwnd, string className)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        var exe = ProcessPath(pid);
        var aumid = WindowAumid(hwnd) ?? PackageAumid(pid);

        if (aumid is null && className == "ApplicationFrameWindow")
        {
            // Store apps live in a CoreWindow of another process hosted inside the frame.
            uint childPid = HostedCoreWindowProcess(hwnd, pid);
            if (childPid != 0)
            {
                aumid = PackageAumid(childPid);
                exe = ProcessPath(childPid) ?? exe;
            }
        }

        if (aumid is null && className == "CabinetWClass"
            && exe is not null && exe.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase))
            aumid = ExplorerAumid;

        return new(aumid, exe);
    }

    static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = Environment.ExpandEnvironmentVariables(path);
        // Shell namespace targets ("::{CLSID}") are not files and cannot identify an exe.
        if (!Path.IsPathFullyQualified(path)) return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }

    static string? WindowAumid(IntPtr hwnd)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreForWindow(hwnd, ref iid, out store);
            var key = PKEY_AppUserModel_ID;
            if (store.GetValue(ref key, out var pv) < 0) return null;
            try
            {
                return pv.vt == VT_LPWSTR ? NullIfEmpty(Marshal.PtrToStringUni(pv.p)) : null;
            }
            finally
            {
                PropVariantClear(ref pv);
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>
    /// 空串和"没有"是一回事：窗口属性里 AUMID 常是空字符串，当真的话 <see cref="Matches"/> 会拿 "" 去比
    /// 目标的 AUMID，永远不相等 —— ChatGPT 这类 Electron 打包应用因此认不到自己的固定图标。
    /// </summary>
    static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    static string? ProcessPath(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? NormalizePath(sb.ToString()) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    static string? PackageAumid(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            uint length = 0;
            GetApplicationUserModelId(h, ref length, null);
            if (length == 0) return null;
            var sb = new StringBuilder((int)length);
            return GetApplicationUserModelId(h, ref length, sb) == 0 ? NullIfEmpty(sb.ToString()) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    static uint HostedCoreWindowProcess(IntPtr frame, uint framePid)
    {
        uint found = 0;
        EnumChildWindows(frame, (child, _) =>
        {
            if (GetClassName(child) != "Windows.UI.Core.CoreWindow") return true;
            GetWindowThreadProcessId(child, out uint pid);
            if (pid == framePid) return true;
            found = pid;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace MacDock.Core;

/// <summary>
/// 判断两个目标字符串是否指向同一个应用（图标设置、固定项、启动台去重共用）。
///
/// 除了字符串相等与 <see cref="AppIdentity"/>（AUMID / 解析出的 exe）之外，还处理磁盘上真实存在的
/// 两类“别名”：
///   · MSIX / 商店应用在 AppsFolder 里的条目（<c>shell:AppsFolder\&lt;AUMID&gt;</c>）和用户固定的
///     exe（如 FilmCraft：AppsFolder 给的是不透明 ID，exe 是 D:\filmcraft\filmcraft.exe）；
///   · 安装器（MSI 广告快捷方式）指向 Windows\Installer\…\foo.ico 的快捷方式，解析不出真实 exe。
/// 这两类别名靠显示名 / exe 的 ProductName 归一化后相等来认（只在至少有一方是 shell 项或不透明目标时才启用，
/// 两个普通 exe 仍严格按 AppIdentity 比较，避免同名程序串设置）。
/// </summary>
internal static class AppTargets
{
    static readonly ConcurrentDictionary<string, string[]> NameCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool Same(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        return SameCore(a!, AppIdentity.FromTarget(a!), b!, AppIdentity.FromTarget(b!));
    }

    /// <summary>同一套判据，但用调用方已经解析好的身份，避免批量去重时反复读快捷方式/文件时间。</summary>
    internal static bool SameCore(string a, AppIdentity ia, string b, AppIdentity ib)
    {
        if (ia.Matches(ib)) return true;
        bool shellA = IsShell(a), shellB = IsShell(b);
        if (shellA && shellB) return false;
        if (shellA != shellB || Opaque(ia) != Opaque(ib))
            return NamesIntersect(NamesOf(a), NamesOf(b));
        return false;
    }

    static bool IsShell(string target) =>
        target.StartsWith(ShellItems.AppsFolder, StringComparison.OrdinalIgnoreCase)
        || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

    /// <summary>解析不出真实 exe（打包应用、MSI 的 .ico 图标壳等）算不透明目标。</summary>
    static bool Opaque(AppIdentity id) =>
        string.IsNullOrWhiteSpace(id.ExePath)
        || !id.ExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        || !File.Exists(id.ExePath);

    static string[] NamesOf(string target)
    {
        string expanded = Environment.ExpandEnvironmentVariables(target);
        long stamp = 0;
        try { if (File.Exists(expanded)) stamp = File.GetLastWriteTimeUtc(expanded).Ticks; }
        catch (Exception) { /* ignore */ }
        string key = expanded + "\u001f" + stamp;
        return NameCache.GetOrAdd(key, _ => ComputeNames(expanded));
    }

    static string[] ComputeNames(string target)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? raw)
        {
            string? n = NormalizeName(raw);
            if (!string.IsNullOrEmpty(n)) names.Add(n!);
        }

        try
        {
            if (IsShell(target))
            {
                Add(ShellItems.DisplayName(target));
                return names.ToArray();
            }
            if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                Add(Path.GetFileNameWithoutExtension(target));
                Add(ShellItems.DisplayName(target));
                var exe = AppIdentity.FromTarget(target).ExePath;
                if (!string.IsNullOrWhiteSpace(exe)) AddExe(exe!);
                return names.ToArray();
            }
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                AddExe(target);
                return names.ToArray();
            }
            Add(Path.GetFileNameWithoutExtension(target));
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Resolving app aliases for {target}");
        }
        return names.ToArray();

        void AddExe(string exe)
        {
            Add(Path.GetFileNameWithoutExtension(exe));
            if (!File.Exists(exe)) return;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                Add(info.ProductName);
            }
            catch (Exception) { /* not a versioned exe */ }
        }
    }

    internal static string? NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var sb = new System.Text.StringBuilder(raw.Length);
        bool hasCjk = false;
        foreach (char c in raw)
        {
            if (!char.IsLetterOrDigit(c)) continue;
            if (c >= 0x4E00 && c <= 0x9FFF) hasCjk = true;
            sb.Append(char.ToLowerInvariant(c));
        }
        // 中文二字应用名（微信 / 钉钉）很常见，不能因为不足 3 个字符就把别名整条丢掉
        if (sb.Length < 2) return null;
        return sb.Length >= 3 || hasCjk ? sb.ToString() : null;
    }

    internal static bool NamesIntersect(IEnumerable<string> a, IEnumerable<string> b)
    {
        var set = a as HashSet<string> ?? new HashSet<string>(a, StringComparer.OrdinalIgnoreCase);
        return b.Any(set.Contains);
    }
}

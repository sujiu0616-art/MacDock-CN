using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 图标缓存：同一个目标只解一次 shell 图标。
///
/// 每次新窗口出现，Dock 都会为它新建一个运行项；原来每条都要走一遍 Shell 的图标解出（COM 调用，
/// 几十到几百毫秒，且在 UI 线程上）—— 启动应用后那一下卡顿就是这么来的。
///
/// 现在有三层：内存（<see cref="Cache"/>，按 目标+样式+尺寸 分键）、磁盘（<see cref="IconCache"/>，
/// 跨进程复用：<c>--launchpad</c> 每次都是新进程）、最后才真去解 shell 图标。
/// </summary>
internal static class Icons
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="size">解码边长；0 = 用 <see cref="ShellItems.IconPixels"/>（Dock 自己的显示尺寸）。</param>
    /// <param name="hint">
    /// 样式名单用的名字。传了就用它判断白底/吸色名单，比如 .lnk 条目要传它解析出来的 exe
    /// （拿 "Google Chrome.lnk" 去比对，名单里的 "chrome" 永远匹配不上）。
    /// </param>
    public static ImageSource? For(string target, string? style = null, int size = 0, string? hint = null)
    {
        if (string.IsNullOrEmpty(target)) return null;
        if (size <= 0) size = ShellItems.IconPixels;
        hint ??= target;
        bool dark = Theme.IsDark;
        // 缓存键必须带样式、尺寸和主题：同一个目标可能分别按 "white" / "raw" 加工，也可能一边 76 px（Dock）
        // 一边 128 px（启动台），深浅模式的描边也不是同一套；只按 target 存会让先加载的那份串到后面所有请求上。
        string key = Key(target, style, size, dark);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        // 内置默认图标库优先：这 25 个 Windows/Microsoft 系统应用用随程序分发的预渲染图标，
        // 不依赖本机 shell 取图，默认外观固定。显式改成别的样式时 IconLibrary.For 返回 null，照旧现算。
        if (IconLibrary.For(target, hint, style, dark) is { } builtIn)
        {
            Cache[key] = builtIn;
            return builtIn;
        }

        if (IconCache.Load(key) is { } fromDisk)
        {
            Cache[key] = fromDisk;
            return fromDisk;
        }

        var raw = ShellItems.Icon(target, size);
        ImageSource? icon = IconArt.Squircle(raw, size, hint, style, dark);

        if (raw is null) Log.Info($"Icon: shell returned nothing for '{target}'");
        else if (icon is null) Log.Info($"Icon: squircle failed for '{target}' ({raw.PixelWidth}x{raw.PixelHeight})");
        if (icon is BitmapSource bitmap) IconCache.Save(key, bitmap);
        Cache[key] = icon;
        return icon;
    }

    /// <summary>清空缓存（用户换了自定义图标后要重新解一次）：内存 + 磁盘。</summary>
    public static void Invalidate()
    {
        Cache.Clear();
        IconCache.Clear();
    }

    /// <summary>
    /// 只丢掉这一条目标的缓存（改了它的样式 / 图标文件后重解）—— 别用 <see cref="Invalidate"/>，
    /// 那会把另外 80 多个图标一起作废，下次打开启动台又得全部重解。
    /// </summary>
    public static void Forget(string target)
    {
        // 键是 "v1|目标\u001f样式…"（自定义图标那条前面还有 "file:"），所以按 "|目标\u001f" 找
        var marker = "|" + target + "\u001f";
        foreach (var key in Cache.Keys.Where(k => k.Contains(marker, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Cache.TryRemove(key, out _);
            IconCache.Delete(key);
        }
    }

    /// <summary>
    /// 从用户指定的文件加载图标。
    /// 支持 png / ico / jpg 这类图片；如果是 exe / dll，走 shell 的资源图标。
    /// 加载结果同样过一遍 Squircle，保证和别的图标一样是圆角方块。
    /// </summary>
    public static ImageSource? FromFile(string path, string? style = null, int size = 0)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (size <= 0) size = ShellItems.IconPixels;
        string full;
        try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))); }
        catch { return null; }
        if (!File.Exists(full)) { Log.Info($"Icon: custom file not found: {full}"); return null; }

        bool dark = Theme.IsDark;
        string key = "file:" + Key(full, style, size, dark);
        if (Cache.TryGetValue(key, out var hit)) return hit;
        if (IconCache.Load(key) is { } fromDisk)
        {
            Cache[key] = fromDisk;
            return fromDisk;
        }

        ImageSource? raw = null;
        try
        {
            string ext = Path.GetExtension(full).ToLowerInvariant();
            raw = ext switch
            {
                ".exe" or ".dll" => ShellItems.Icon(full, size),
                _ => LoadImageFile(full, size),
            };
        }
        catch (Exception ex) { Log.Info($"Icon: failed to load {full}: {ex.Message}"); }

        if (raw is null) { Cache[key] = null; return null; }
        var icon = IconArt.Squircle(raw, size, full, style, dark);
        if (icon is BitmapSource bitmap) IconCache.Save(key, bitmap);
        Cache[key] = icon;
        Log.Info($"Icon: custom {Path.GetFileName(full)} -> {icon?.Width ?? 0}x{icon?.Height ?? 0}");
        return icon;
    }

    /// <summary>
    /// 缓存键：加工规则版本 + 目标 + 样式 + 尺寸 + 文件时间戳
    /// （程序更新后图标自己变新；加工规则改了旧缓存也不会赖着不走）。
    /// </summary>
    static string Key(string target, string? style, int size, bool dark)
    {
        long stamp = 0;
        try { if (File.Exists(target)) stamp = File.GetLastWriteTimeUtc(target).Ticks; }
        catch (Exception) { /* 取不到时间就当不变，退化成"检查不到更新" */ }
        return "v" + IconCache.Version + "|" + target + "\u001f" + (style ?? "") + "\u001f" + size + "\u001f" + stamp + "\u001f" + (dark ? "d" : "l");
    }

    static ImageSource? LoadImageFile(string path, int size)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        // 解码到图标处理用的尺寸就够，原图多大都不影响内存
        bmp.DecodePixelWidth = Math.Max(size, 256);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 图标缓存：同一个目标只解一次 shell 图标。
///
/// 每次新窗口出现，Dock 都会为它新建一个运行项；原来每条都要走一遍 Shell 的图标解出（COM 调用，
/// 几十到几百毫秒，且在 UI 线程上）—— 启动应用后那一下卡顿就是这么来的。
/// </summary>
internal static class Icons
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? For(string target, string? style = null)
    {
        if (string.IsNullOrEmpty(target)) return null;
        // 缓存键必须带样式：同一个目标可能分别按 "white" / "raw" / null 加工，
        // 只按 target 存会让先加载的样式串到后面所有请求上（图标样式选择失效）。
        string key = target + "\u001f" + (style ?? "");
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var raw = ShellItems.Icon(target);
        ImageSource? icon = IconArt.Squircle(raw, 0, target, style);

        if (raw is null) Log.Info($"Icon: shell returned nothing for '{target}'");
        else if (icon is null) Log.Info($"Icon: squircle failed for '{target}' ({raw.PixelWidth}x{raw.PixelHeight})");
        Cache[key] = icon;
        return icon;
    }

    /// <summary>清空缓存（用户换了自定义图标后要重新解一次）。</summary>
    public static void Invalidate() => Cache.Clear();

    /// <summary>
    /// 从用户指定的文件加载图标。
    /// 支持 png / ico / jpg 这类图片；如果是 exe / dll，走 shell 的资源图标。
    /// 加载结果同样过一遍 Squircle，保证和别的图标一样是圆角方块。
    /// </summary>
    public static ImageSource? FromFile(string path, string? style = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full;
        try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))); }
        catch { return null; }
        if (!File.Exists(full)) { Log.Info($"Icon: custom file not found: {full}"); return null; }

        string key = "file:" + full + "\u001f" + (style ?? "");
        if (Cache.TryGetValue(key, out var hit)) return hit;

        ImageSource? raw = null;
        try
        {
            string ext = Path.GetExtension(full).ToLowerInvariant();
            raw = ext switch
            {
                ".exe" or ".dll" => ShellItems.Icon(full),
                _ => LoadImageFile(full),
            };
        }
        catch (Exception ex) { Log.Info($"Icon: failed to load {full}: {ex.Message}"); }

        if (raw is null) { Cache[key] = null; return null; }
        var icon = IconArt.Squircle(raw, 0, full, style);
        Cache[key] = icon;
        Log.Info($"Icon: custom {Path.GetFileName(full)} -> {icon?.Width ?? 0}x{icon?.Height ?? 0}");
        return icon;
    }

    static ImageSource? LoadImageFile(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        // 解码到图标处理用的尺寸就够，原图多大都不影响内存
        bmp.DecodePixelWidth = Math.Max(ShellItems.IconPixels, 256);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 图标缓存（磁盘）。启动台每次打开都要摆 80 多个图标，每个都要过一遍 shell 的 COM 取图 + 重新
/// 裁边缩放 —— 串行实测 **19 秒**才填完（用户："加载很慢你知道吗"）。内存缓存救不了它：
/// <c>--launchpad</c> 是独立进程，关掉就没了。所以把加工好的图标落成 PNG，下次直接读文件。
///
/// 缓存键里带目标文件的最后写入时间：程序更新后图标会自己变新，不会一直用旧图。
/// </summary>
internal static class IconCache
{
    /// <summary>超过这个数量就按最早访问时间清掉一批 —— 128 px 的 PNG 一张 20~40 KB，别无限长。</summary>
    const int MaxFiles = 400;

    /// <summary>
    /// 图标加工规则的版本号，进缓存键。改了 <see cref="IconArt"/> 的底板规则 / 尺寸算法就 +1，
    /// 旧缓存自动失效 —— 否则升级后屏幕上还是老图（测试里就撞上过：缓存里是上一版的渲染）。
    /// </summary>
    public const int Version = 10;

    static string Folder => Path.Combine(AppPaths.Home, "icon-cache");

    /// <summary>读缓存；没有或坏了返回 null。</summary>
    public static BitmapSource? Load(string key)
    {
        var path = PathFor(key);
        try
        {
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;   // 立刻读完，别留着文件句柄
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Log.Info($"Icon cache miss (unreadable): {path} - {ex.Message}");
            return null;
        }
    }

    /// <summary>写缓存（失败只记日志，不影响图标本身）。</summary>
    public static void Save(string key, BitmapSource icon)
    {
        var path = PathFor(key);
        try
        {
            Directory.CreateDirectory(Folder);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(icon));
            // 先写临时文件再原子替换：并发解图标时不会读到写了一半的 PNG
            var temp = path + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";
            using (var stream = File.Create(temp)) encoder.Save(stream);
            File.Move(temp, path, overwrite: true);
            Trim();
        }
        catch (Exception ex)
        {
            Log.Info($"Icon cache write failed: {path} - {ex.Message}");
        }
    }

    /// <summary>删掉一条缓存（改了样式 / 图标文件后重解这一条）。</summary>
    public static void Delete(string key)
    {
        try
        {
            var path = PathFor(key);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Info($"Icon cache delete failed: {ex.Message}");
        }
    }

    /// <summary>清空（换图标样式 / 自定义图标后由 <see cref="Icons.Invalidate"/> 调用）。</summary>
    public static void Clear()
    {
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Info($"Icon cache clear failed: {ex.Message}");
        }
    }

    static string PathFor(string key)
    {
        // FNV-1a：够短、够稳，不用引 System.Security.Cryptography
        uint hash = 2166136261;
        foreach (char c in key)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return Path.Combine(Folder, hash.ToString("x8") + ".png");
    }

    /// <summary>数量超限就删掉最久没被访问的那一批（按最后访问时间，不看写入顺序）。</summary>
    static void Trim()
    {
        try
        {
            var files = new DirectoryInfo(Folder).GetFiles("*.png");
            if (files.Length <= MaxFiles) return;
            foreach (var file in files.OrderBy(f => f.LastAccessTimeUtc).Take(files.Length - MaxFiles))
                file.Delete();
        }
        catch (Exception ex)
        {
            Log.Info($"Icon cache trim failed: {ex.Message}");
        }
    }
}

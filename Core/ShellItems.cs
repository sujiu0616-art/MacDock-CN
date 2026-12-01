using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.Core;

/// <summary>Names and high-resolution icons for anything the shell can parse: files, shortcuts, folders, Store apps.</summary>
internal static class ShellItems
{
    public const string AppsFolder = @"shell:AppsFolder\";
    /// <summary>
    /// 图标解码边长（像素）。原来是写死 256：Dock 最大只显示到 ~114px，多出来的分辨率纯浪费，
    /// 每张 256×256 的 Pbgra32 位图要 256KB。现在按实际显示尺寸给，默认 128（≈65KB/张）。
    /// </summary>
    public static int IconPixels { get; set; } = 128;

    public static bool Exists(string parsingName)
    {
        var item = Create(parsingName);
        if (item is null) return false;
        Marshal.ReleaseComObject(item);
        return true;
    }

    public static string? DisplayName(string parsingName)
    {
        var item = Create(parsingName);
        if (item is null) return null;
        try
        {
            item.GetDisplayName(SIGDN_NORMALDISPLAY, out var name);
            return name;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>Reads a string property (e.g. a shortcut's target or AppUserModelID), or null.</summary>
    public static string? GetString(string parsingName, PROPERTYKEY key)
    {
        var item = Create(parsingName);
        if (item is null) return null;
        try
        {
            if (item is not IShellItem2 item2) return null;
            return item2.GetString(ref key, out var value) >= 0 && !string.IsNullOrWhiteSpace(value) ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>
    /// 取这个 shell 项的图标，裁边居中成统一视觉重量。
    /// <paramref name="pixels"/> 不给就用全局的 <see cref="IconPixels"/>（Dock 按自己的显示尺寸设）；
    /// 启动台要 128 px，传参数进来，别去改全局那个值（两个窗口会打架）。
    /// </summary>
    public static BitmapSource? Icon(string parsingName, int pixels = 0)
    {
        int size = pixels > 0 ? pixels : IconPixels;
        // .exe 先直接从它自己的资源里抽大图标。走 shell 的 IShellItemImageFactory 时，个别程序
        // （实测 Xournal++）拿到的是**文件类型关联图标**（一张白纸），而不是它真正画的那个图标。
        if (parsingName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(parsingName))
        {
            var fromResource = FromExeResource(parsingName, size);
            if (fromResource is not null) return Normalize(fromResource, size);
        }

        var item = Create(parsingName);
        if (item is null) return null;
        try
        {
            if (item is not IShellItemImageFactory factory) return null;
            var requested = new SIZE { cx = size, cy = size };
            if (factory.GetImage(requested, SIIGBF_ICONONLY, out var hbm) < 0 || hbm == IntPtr.Zero)
            {
                if (factory.GetImage(requested, SIIGBF_RESIZETOFIT, out hbm) < 0 || hbm == IntPtr.Zero) return null;
            }
            try
            {
                var raw = FromHBitmap(hbm);
                return raw is null ? null : Normalize(raw, size);
            }
            finally
            {
                DeleteObject(hbm);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Icon of {parsingName}");
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint PrivateExtractIcons(string file, int index, int cx, int cy,
        IntPtr[] icons, uint[] iconIds, uint count, uint flags);

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    /// <summary>按指定边长从 exe 的资源里取第 0 号图标（Windows 会挑最接近的尺寸并缩放）。</summary>
    static BitmapSource? FromExeResource(string path, int px)
    {
        var handles = new IntPtr[1];
        var ids = new uint[1];
        try
        {
            if (PrivateExtractIcons(path, 0, px, px, handles, ids, 1, 0) == 0) return null;
            if (handles[0] == IntPtr.Zero) return null;
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex)
        {
            Log.Info($"Icon resource of {path} failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (handles[0] != IntPtr.Zero) DestroyIcon(handles[0]);
        }
    }

    [DllImport("shell32.dll")]
    static extern IntPtr ILCombine(IntPtr parent, IntPtr child);
    [DllImport("shell32.dll")]
    static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

    /// <summary>
    /// The parsing names of the items in a shell drag ("Shell IDList Array", a CIDA): file paths for
    /// files, <c>::{CLSID}</c> names for virtual items such as This PC or Control Panel, which carry no path.
    /// </summary>
    public static List<string> FromIdListArray(byte[] cida)
    {
        var result = new List<string>();
        if (cida.Length < 8) return result;
        var memory = Marshal.AllocHGlobal(cida.Length);
        try
        {
            Marshal.Copy(cida, 0, memory, cida.Length);
            // CIDA: item count, then offsets of the parent folder's ID list and of each item's (relative) one.
            int count = Marshal.ReadInt32(memory);
            if (count <= 0 || 4 + (count + 1) * 4 > cida.Length) return result;
            var parent = memory + Marshal.ReadInt32(memory, 4);
            for (int i = 0; i < count; i++)
            {
                var child = memory + Marshal.ReadInt32(memory, 8 + i * 4);
                var absolute = ILCombine(parent, child);
                if (absolute == IntPtr.Zero) continue;
                try
                {
                    if (SHGetNameFromIDList(absolute, SIGDN_DESKTOPABSOLUTEPARSING, out var name) != 0 || name == IntPtr.Zero) continue;
                    var text = Marshal.PtrToStringUni(name);
                    Marshal.FreeCoTaskMem(name);
                    if (!string.IsNullOrEmpty(text)) result.Add(text);
                }
                finally
                {
                    ILFree(absolute);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the dropped items");
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
        return result;
    }

    /// <summary>A shell item without a file path, such as This PC (<c>::{20D04FE0-…}</c>).</summary>
    public static bool IsVirtual(string target) => target.StartsWith("::", StringComparison.Ordinal);

    /// <summary>
    /// 能不能作为一个 Dock / 启动台条目：磁盘上的文件、文件夹，或者 shell 解析得出来的命名空间项
    /// （<c>shell:AppsFolder\&lt;AUMID&gt;</c>、<c>::{CLSID}</c>）。打包应用（Store / MSIX）只有后一条路。
    /// </summary>
    public static bool IsAppTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        if (File.Exists(target) || Directory.Exists(target)) return true;
        return (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || IsVirtual(target)) && Exists(target);
    }

    /// <summary>
    /// 把用户/拖放/命令行给的东西统一成能存进配置的解析名。
    ///
    /// 三种来源会被改写成 <c>shell:AppsFolder\&lt;AUMID&gt;</c>：
    ///   1. 裸 AUMID（<c>OpenAI.Codex_xxx!App</c>）—— 从开始菜单把打包应用拖出来，shell 给的就是这串；
    ///   2. WindowsApps 里的 exe（从任务管理器「打开文件所在位置」拖过来）—— 直接 CreateProcess 跑打包应用会失败，
    ///      必须经包身份启动，所以按目录名反出 PackageFamilyName 换回 AUMID；
    ///   3. 本来就是 shell: 的，原样返回。
    /// 认不出来的一律原样返回，交给 <see cref="IsAppTarget"/> 判定。
    /// </summary>
    public static string NormalizeAppTarget(string? target)
    {
        var text = (target ?? "").Trim().Trim('"');
        if (text.Length == 0) return text;
        if (text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return text;
        if (IsBareAumid(text)) return AppsFolder + text;
        if (text.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
            && AumidFromPackageFolder(text) is { } fromFolder)
            return AppsFolder + fromFolder;
        return text;
    }

    /// <summary><c>PackageFamilyName!AppId</c>：没有路径分隔符，中间一个感叹号。</summary>
    static bool IsBareAumid(string text) =>
        text.Contains('!') && !text.Contains('\\') && !text.Contains('/') && !File.Exists(text);

    /// <summary>
    /// <c>C:\Program Files\WindowsApps\&lt;Name_Version_Arch__PublisherId&gt;\…</c> →
    /// <c>Name_PublisherId!App</c>（目录名的第一段 + 最后一段拼出 PackageFamilyName）。
    /// 拼出来的 AUMID 要先在 AppsFolder 里验一下，避免猜错。
    /// </summary>
    static string? AumidFromPackageFolder(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        int at = Array.FindIndex(parts, p => p.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
        if (at < 0 || at + 1 >= parts.Length) return null;
        var folder = parts[at + 1];
        var segments = folder.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) return null;
        var aumid = segments[0] + "_" + segments[^1] + "!App";
        return Exists(AppsFolder + aumid) ? aumid : null;
    }

    /// <summary>
    /// 列出 <c>shell:AppsFolder</c> 里的应用（打包应用的唯一出处：它们在开始菜单目录里没有 .lnk）。
    /// 用一次 Shell.Application 晚绑定 —— 和 <see cref="LaunchpadModel.ShortcutTargets"/> 同一套做法，
    /// 不值得为 200 来条枚举再写一个 IShellItem 的 COM 声明。调用方在后台线程跑。
    /// </summary>
    public static List<(string Name, string Aumid)> AppsFolderApps()
    {
        var result = new List<(string, string)>();
        object? shell = null, folder = null, items = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return result;
            shell = Activator.CreateInstance(type);
            folder = type.InvokeMember("Namespace", System.Reflection.BindingFlags.InvokeMethod, null, shell, ["shell:AppsFolder"]);
            if (folder is null) return result;
            items = folder.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, folder, null);
            if (items is null) return result;

            var itemsType = items.GetType();
            int count = Convert.ToInt32(itemsType.InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, items, null));
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = itemsType.InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, items, [i]);
                    if (item is null) continue;
                    var name = item.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, item, null) as string;
                    var aumid = item.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, item, null) as string;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(aumid))
                        result.Add((name.Trim(), aumid.Trim()));
                }
                catch (Exception ex)
                {
                    Log.Info($"AppsFolder item {i} skipped: {ex.Message}");
                }
                finally
                {
                    if (item is not null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Listing shell:AppsFolder");
        }
        finally
        {
            if (items is not null && Marshal.IsComObject(items)) Marshal.FinalReleaseComObject(items);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
        return result;
    }

    static IShellItem? Create(string parsingName)
    {
        try
        {
            SHCreateItemFromParsingName(Environment.ExpandEnvironmentVariables(parsingName), IntPtr.Zero,
                typeof(IShellItem).GUID, out var obj);
            return (IShellItem)obj;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Copies a 32-bit shell HBITMAP into a WPF bitmap, keeping its alpha channel.</summary>
    static BitmapSource? FromHBitmap(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = bm.bmHeight;
        if (w <= 0 || h <= 0) return null;

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down rows
                biPlanes = 1,
                biBitCount = 32,
            },
        };
        var px = new byte[w * h * 4];
        var dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bmi, 0) == 0) return null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, dc);
        }

        bool hasAlpha = false, premultiplied = true;
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            if (a != 0) hasAlpha = true;
            if (px[i] > a || px[i + 1] > a || px[i + 2] > a) premultiplied = false;
        }
        if (!hasAlpha)
        {
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            premultiplied = true;
        }

        var src = BitmapSource.Create(w, h, 96, 96,
            premultiplied ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, px, w * 4);
        src.Freeze();
        return src;
    }

    /// <summary>
    /// Shell icons carry wildly different transparent margins. Crop to the visible pixels and
    /// scale them to a fixed share of the tile, the way every macOS icon follows the same grid.
    /// </summary>
    static BitmapSource Normalize(BitmapSource src, int size, double fill = 0.88)
    {
        int w = src.PixelWidth, h = src.PixelHeight;
        var fmtSrc = src.Format == PixelFormats.Pbgra32 || src.Format == PixelFormats.Bgra32
            ? src
            : new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
        var px = new byte[w * h * 4];
        fmtSrc.CopyPixels(px, w * 4, 0);

        // Some shell icons are resized by Windows from a much smaller source and pick up a
        // faint halo (alpha in the tens, not zero) along the outer edge of the requested canvas.
        // A low threshold here counts that halo as "content" and the icon never gets cropped
        // and enlarged, so this only counts pixels that are meaningfully opaque.
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (px[row + x * 4 + 3] <= 127) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < 0) return src;

        double boxW = maxX - minX + 1, boxH = maxY - minY + 1;
        double k = size * fill / Math.Max(boxW, boxH);
        double cx = (minX + boxW / 2) * k, cy = (minY + boxH / 2) * k;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(src, new Rect(size / 2.0 - cx, size / 2.0 - cy, w * k, h * k));
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 图标美术：把 Windows 上千奇百怪的图标统一成 macOS Dock 那套外观。
///
/// Windows 图标有方有圆、大多还是**透明背景 + 一个图形**（Chrome 是彩色圆、DeepSeek 是白色圆）。
/// 只做圆角裁切的话，透明区域依旧透明，一排看过去还是"有的圆有的方"。
///
/// 所以按 Apple HIG 的做法补两步：
///   1. 量四角的 alpha —— 透得厉害就说明这是"图形图标"，需要垫一层底板
///   2. 底板颜色取图标自身的平均色，再按亮度差拉开对比，保证白图/黑图都不糊
/// 有底板的图标内容缩到 78%（HIG: 图标填充约 80% 画布），没底板的老实铺满。
/// 最后统一裁 22.5% 圆角的方块。
/// </summary>
internal static class IconArt
{
    /// <summary>
    /// 圆角半径占边长的比例。
    /// Rosenfeld 用 CGPath 逐点反解验证过：**continuous 曲线 + 0.225** 和 macOS 图标模板的
    /// 像素误差为 0（换成圆弧想要同样观感得再调大 10~15%）。这个数不能按"看起来差不多圆"改。
    /// </summary>
    const double CornerRatio = 0.225;

    /// <summary>
    /// 图标的形状：Apple 连续圆角，和玻璃板同一套曲线。
    /// 图标是正方形，短边空间永远够（half/r = 0.5/0.225 ≈ 2.22 > K），拿到的是完整 squircle。
    ///
    /// 注意这里必须写全名：<c>IconArt</c> 自己有个叫 <c>Squircle</c> 的方法，
    /// 裸写 <c>Squircle.Create</c> 会被解析成那个方法组。
    /// </summary>
    static Geometry IconShape(Rect rect, double side) =>
        global::MacDock.Core.Squircle.Create(rect, side * CornerRatio);

    /// <summary>
    /// 内容在底板上的填充比例。
    /// 这里**不再缩进**：Apple HIG 那个 80% 说的是"画图标时预留边距"（设计侧），
    /// 后处理再缩一次等于双层留白，底板就显得又粗又空（用户："黑边多、占比不和谐"）。
    /// 底板只负责把透明区域填上颜色，图标本身按原始比例铺满。
    /// </summary>
    const double ContentRatio = 1.0;

    /// <summary>底板的不透明度。0xFF 是实心，图标坐在一块实色板上会显闷。</summary>
    const byte PlateAlpha = 0xC0;

    // 176 足够：Dock 图标放大到最大也只有 76 DIU（150% 下 114px），256 是 2.2 倍过采样、每张多占 150KB。
    /// <summary>
    /// 需要**白色底板**的图标（按 exe 文件名匹配）。
    /// 这几个是"异形"：VSCode 的斜方块、FlClash/Obsidian 的抽象形状、
    /// Chrome/Edge/Firefox 的圆形 —— 吸色填满会把它们糊成一块，只能套白底。
    /// 其余图标（微信/B站/网易云这类本身就是彩色方块的）继续吸自己的边缘色。
    /// </summary>
    /// 只写**不含扩展名**的名字。因为它们既可能出现在 exe 路径里（…\Code.exe），
    /// 也可能出现在 UWP 的 AUMID 里（shell:AppsFolder\MSEdge）——
    /// 按带 .exe 的全名匹配会漏掉 AUMID 那种（Edge 就是这么漏的）。
    static readonly HashSet<string> WhitePlateTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "code",            // Visual Studio Code
        "flclash",         // FlClash
        "obsidian",        // Obsidian
        "chrome",          // Google Chrome
        "msedge",          // Microsoft Edge（配置里是 shell:AppsFolder\MSEdge）
        "firefox",         // Firefox
        // 2026-11-10 用户点名要白底的：
        "chrome_proxy",    // Gmail —— Windows 上的 Gmail 是 Chrome PWA，目标是 chrome_proxy.exe；
                           //   其它 Chrome PWA 也走这个 exe，会一起变白底（视觉上不算错）
        "matlab",          // MATLAB R2024a（D:\matlab\bin\matlab.exe）
        "canva",           // Canva
        "wxwork",          // 企业微信
        "pycharm64",       // PyCharm 2026.1
        "steam",           // Steam
        "telegram",        // Telegram
        "winmemorycleaner",// Windows Memory Cleaner（快捷方式指向桌面上的 exe）
    };

    /// <summary>
    /// 需要**深色底板**的图标：图形本身是浅色的，套白底就成了白底白图，等于没画。
    /// Nahimic Companion 那个 N 是白色描线，白底上几乎看不见。
    /// </summary>
    static readonly HashSet<string> DarkPlateTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "nahimicnotifsys", // Nahimic Companion（NhNotifSys\nahimic\nahimicNotifSys.exe）
    };

    /// <summary>深色底板的颜色：接近纯黑但比 #000 柔和，白色图形坐上去不刺眼。</summary>
    static readonly Color DarkPlateColor = Color.FromRgb(0x1A, 0x1A, 0x1D);

    /// <summary>白色底板上图标占的边长比例。</summary>
    const double WhitePlateContent = 0.85;

    /// <param name="hint">图标来源（exe 路径或自定义文件路径），用来判断要不要套白底。</param>
    public static ImageSource? Squircle(ImageSource? icon, int size = 0, string? hint = null, string? style = null)
    {
        if (icon is null) return null;
        if (size <= 0) size = ShellItems.IconPixels;
        try
        {
            // 逐项指定优先：style 非空就用它，否则按 hint 推断默认路径。
            // 这样 6 个异形图标是默认规则，个别图标可以在配置里单独改成 white/fill/raw/#RRGGBB。
            string s = style?.Trim().ToLowerInvariant() ?? "";
            if (s.Length > 0 && s != "auto")
            {
                if (s == "white") return AsWhitePlate(icon, size);
                if (s == "fill") return AsFilled(icon, size);
                if (s == "raw") return AsRaw(icon, size);
                if (s.StartsWith('#') && TryParseColor(s, out var custom)) return AsColorPlate(icon, size, custom);
            }
            if (WantsPlate(DarkPlateTargets, hint)) return AsDarkPlate(icon, size);
            return WantsPlate(WhitePlateTargets, hint) ? AsWhitePlate(icon, size) : AsFilled(icon, size);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Rounding an icon");
            return icon;
        }
    }

    /// <summary>解析 #RGB / #RRGGBB。</summary>
    static bool TryParseColor(string text, out Color color)
    {
        color = default;
        var hex = text.TrimStart('#');
        try
        {
            if (hex.Length == 3)
                hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
            if (hex.Length != 6) return false;
            color = Color.FromRgb(
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex[2..4], 16),
                Convert.ToByte(hex[4..6], 16));
            return true;
        }
        catch { return false; }
    }

    /// <summary>只裁圆角，什么都不填（保留图标原本的透明背景）。</summary>
    static ImageSource AsRaw(ImageSource icon, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(IconShape(new Rect(0, 0, size, size), size));
            double scale = Math.Max(size / icon.Width, size / icon.Height);
            double w = icon.Width * scale, h = icon.Height * scale;
            dc.DrawImage(icon, new Rect((size - w) / 2, (size - h) / 2, w, h));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>用指定颜色填满，再叠原图标（铺满）+ 裁圆角。</summary>
    static ImageSource AsColorPlate(ImageSource icon, int size, Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(IconShape(new Rect(0, 0, size, size), size));
            dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, size, size));
            double scale = Math.Max(size / icon.Width, size / icon.Height);
            double w = icon.Width * scale, h = icon.Height * scale;
            dc.DrawImage(icon, new Rect((size - w) / 2, (size - h) / 2, w, h));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>hint（exe / .lnk / AUMID）是否命中某个名单。名单里只写不含扩展名的裸名。</summary>
    static bool WantsPlate(HashSet<string> names, string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint)) return false;
        try
        {
            var file = System.IO.Path.GetFileName(hint.Trim().Trim('"'));
            if (file.Length == 0) return false;
            // 去掉扩展名再比：exe 路径给的是 "Code.exe"，AUMID 给的是 "MSEdge"
            var bare = System.IO.Path.GetFileNameWithoutExtension(file);
            return names.Contains(bare) || names.Contains(file);
        }
        catch { return false; }
    }

    /// <summary>白色底板：满画布的白色圆角方块，原图标缩到 85% 居中。</summary>
    static ImageSource AsWhitePlate(ImageSource icon, int size) => AsPlate(icon, size, Colors.White);

    /// <summary>深色底板：排版和白色底板完全一样（图标同样缩到 85%），只是底色换成深灰。</summary>
    static ImageSource AsDarkPlate(ImageSource icon, int size) => AsPlate(icon, size, DarkPlateColor);

    /// <summary>实色底板 + 缩放居中的图标。</summary>
    static ImageSource AsPlate(ImageSource icon, int size, Color background)
    {
        double content = size * WhitePlateContent;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(IconShape(new Rect(0, 0, size, size), size));
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, size, size));

            double scale = Math.Min(content / icon.Width, content / icon.Height);
            double w = icon.Width * scale, h = icon.Height * scale;
            dc.DrawImage(icon, new Rect((size - w) / 2, (size - h) / 2, w, h));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>方形图标：吸自己的边缘色填满画布，再裁圆角。</summary>
    /// <summary>
    /// 方形图标：吸自己的边缘色填满画布，再叠原图标，最后裁圆角。
    ///
    /// 关键在 **bleed**：填色矩形和图标都比画布大 4%，超出部分由圆角裁掉。
    /// 不这么做的话，图标边缘那一圈抗锯齿的半透明像素会落在画布内部，
    /// 和底下的填色叠出一条淡淡的缝 —— 看着就是"没有浑然一体"。
    /// 放大 4% 之后，裁切边界落在图标的实心区域里，边缘就是纯粹的同一种颜色。
    /// </summary>
    static ImageSource AsFilled(ImageSource icon, int size)
    {
        const double Bleed = 0.04;          // 单边溢出比例
        double over = size * Bleed;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(IconShape(new Rect(0, 0, size, size), size));

            var plate = EdgeColor(icon);
            if (plate is not null)
                dc.DrawRectangle(new SolidColorBrush(plate.Value), null,
                    new Rect(-over, -over, size + over * 2, size + over * 2));

            // 图标同样放大 4%：裁切边界落在图标实心区域内部
            double scale = Math.Max(size / icon.Width, size / icon.Height) * (1 + Bleed * 2);
            double w = icon.Width * scale, h = icon.Height * scale;
            dc.DrawImage(icon, new Rect((size - w) / 2, (size - h) / 2, w, h));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// 采样图标"最外圈"的代表色，用来把画布填满。
    ///
    /// 从四条边向内扫，各自记录第一个不透明像素，取这些点的平均。
    /// 用边缘而不是整体平均：微信那种图标中心是大片白色气泡，
    /// 整体平均会偏浅，填满之后气泡周围一圈浅绿很脏。
    /// </summary>
    /// <summary>
    /// 采样图标"最外圈"的代表色，用来把画布填满。
    ///
    /// 取**众数**而不是平均值：图标边缘有抗锯齿和渐变，平均下来会和主体色差一点点，
    /// 填满之后边缘那一圈能看出色差。众数取的是"最外圈出现最多的那个颜色"，
    /// 它才是图标主体真正用的底色。
    ///
    /// 颜色先量化到 16 级再统计，避免同一片色被浮点误差拆成几十个桶。
    /// 只收 alpha >= 250 的像素，半透明的抗锯齿边不参与。
    /// </summary>
    static Color? EdgeColor(ImageSource icon)
    {
        try
        {
            var bmp = ToBgra(icon);
            if (bmp is null) return null;
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            int stride = w * 4;
            var px = new byte[stride * h];
            bmp.CopyPixels(px, stride, 0);

            // 量化后的颜色 -> (计数, 原始 r, g, b 累加)
            var buckets = new Dictionary<int, (int Count, long R, long G, long B)>();

            void Add(int x, int y)
            {
                int i = y * stride + x * 4;
                if (px[i + 3] < 250) return;          // 只要完全实心的，避开抗锯齿边
                byte b = px[i], g = px[i + 1], r = px[i + 2];
                int key = (r >> 4) << 8 | (g >> 4) << 4 | (b >> 4);
                var cur = buckets.TryGetValue(key, out var v) ? v : (0, 0L, 0L, 0L);
                buckets[key] = (cur.Item1 + 1, cur.Item2 + r, cur.Item3 + g, cur.Item4 + b);
            }

            for (int y = 0; y < h; y += 2)
            {
                for (int x = 0; x < w / 4; x++) { int i = y * stride + x * 4; if (px[i + 3] >= 250) { Add(x, y); break; } }
                for (int x = w - 1; x >= w * 3 / 4; x--) { int i = y * stride + x * 4; if (px[i + 3] >= 250) { Add(x, y); break; } }
            }
            for (int x = 0; x < w; x += 2)
            {
                for (int y = 0; y < h / 4; y++) { int i = y * stride + x * 4; if (px[i + 3] >= 250) { Add(x, y); break; } }
                for (int y = h - 1; y >= h * 3 / 4; y--) { int i = y * stride + x * 4; if (px[i + 3] >= 250) { Add(x, y); break; } }
            }

            if (buckets.Count == 0) return null;
            var best = buckets.OrderByDescending(kv => kv.Value.Count).First().Value;
            if (best.Count < 4) return null;     // 边缘几乎没有稳定的实色：不填
            return Color.FromRgb(
                (byte)(best.R / best.Count),
                (byte)(best.G / best.Count),
                (byte)(best.B / best.Count));
        }
        catch { return null; }
    }

    /// <summary>
    /// 不透明像素占整幅的比例。方形图标（哪怕自带圆角）≈1.0，
    /// 圆形图标 ≈ π/4 = 0.785，透明背景的图形更低。
    /// 用它区分"本来就该铺满的方形图标"和"需要垫底板的图形图标"。
    /// </summary>
    static double OpaqueCoverage(ImageSource icon)
    {
        try
        {
            var bmp = ToBgra(icon);
            // 读不到像素时返回 0.5（倾向于"需要底板"）。返回 1 会被判成"已经是方形"，
            // 于是圆形/透明背景的图标就永远拿不到底板 —— 这正是 DeepSeek 圆角看着没生效的原因。
            if (bmp is null) return 0.5;
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            int stride = w * 4;
            var px = new byte[stride * h];
            bmp.CopyPixels(px, stride, 0);

            long opaque = 0, total = 0;
            // 每 2 像素采一个点，250x250 的图约 1.5 万次，够用且快
            for (int y = 0; y < h; y += 2)
            {
                for (int x = 0; x < w; x += 2)
                {
                    if (px[y * stride + x * 4 + 3] > 40) opaque++;
                    total++;
                }
            }
            return total == 0 ? 0.5 : opaque / (double)total;
        }
        catch { return 0.5; }
    }
    /// <summary>四角采样出来的平均不透明度（0..1）。带满底色板的图标接近 1，纯图形图标接近 0。</summary>
    static double CornerAlpha(ImageSource icon)
    {
        try
        {
            var bmp = ToBgra(icon);
            if (bmp is null) return 1;
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            int stride = w * 4;
            var px = new byte[stride * h];
            bmp.CopyPixels(px, stride, 0);

            // 四个 12% 的角，每个角取 3x3 采样
            int box = Math.Max(2, (int)(Math.Min(w, h) * 0.12));
            long sum = 0; int n = 0;
            foreach (var (ox, oy) in new[] { (0, 0), (w - box, 0), (0, h - box), (w - box, h - box) })
            {
                for (int y = oy; y < oy + box; y += Math.Max(1, box / 3))
                {
                    for (int x = ox; x < ox + box; x += Math.Max(1, box / 3))
                    {
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        sum += px[y * stride + x * 4 + 3];
                        n++;
                    }
                }
            }
            return n == 0 ? 1 : sum / (double)n / 255.0;
        }
        catch { return 1; }
    }

    /// <summary>
    /// 底板颜色：取图标中心区域的平均色，再按亮度拉开对比 ——
    /// 图标偏白就垫深色，偏黑就垫浅色，中间调就垫同色系的柔化版本。
    /// </summary>
    static Brush? PlateBrush(ImageSource icon, double radius, int size)
    {
        try
        {
            var bmp = ToBgra(icon);
            if (bmp is null) return null;
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            int stride = w * 4;
            var px = new byte[stride * h];
            bmp.CopyPixels(px, stride, 0);

            // 中心 50% 区域，只统计不透明的像素
            int x0 = w / 4, x1 = w * 3 / 4, y0 = h / 4, y1 = h * 3 / 4;
            long r = 0, g = 0, b = 0; int n = 0;
            for (int y = y0; y < y1; y += 2)
            {
                for (int x = x0; x < x1; x += 2)
                {
                    int i = y * stride + x * 4;
                    if (px[i + 3] < 160) continue;
                    b += px[i]; g += px[i + 1]; r += px[i + 2]; n++;
                }
            }
            if (n == 0) return null;

            byte ar = (byte)(r / n), ag = (byte)(g / n), ab = (byte)(b / n);
            // 亮度（Rec.709）
            double lum = (0.2126 * ar + 0.7152 * ag + 0.0722 * ab) / 255.0;

            Color plate = lum switch
            {
                // 亮图标 → 深底
                > 0.72 => Color.FromArgb(PlateAlpha, 0x2A, 0x2A, 0x30),
                // 暗图标 → 浅底
                < 0.28 => Color.FromArgb(PlateAlpha, 0xE4, 0xE4, 0xE8),
                // 中间调 → 同色系压暗一点，保留图标的气质
                _ => Blend(ar, ag, ab, 0.32),
            };

            return new SolidColorBrush(plate);
        }
        catch { return null; }
    }

    /// <summary>把颜色压暗（factor 越小越暗），用作中间调图标的底板。</summary>
    static Color Blend(byte r, byte g, byte b, double factor) =>
        Color.FromArgb(0xFF,
            (byte)Math.Clamp(r * factor + 18, 0, 255),
            (byte)Math.Clamp(g * factor + 18, 0, 255),
            (byte)Math.Clamp(b * factor + 18, 0, 255));

    static BitmapSource? ToBgra(ImageSource icon)
    {
        if (icon is BitmapSource b)
        {
            if (b.Format != PixelFormats.Bgra32 && b.Format != PixelFormats.Pbgra32)
                b = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            return b;
        }

        // 不是 BitmapSource（DrawingImage / DrawingGroup 等）：先渲染成位图再取像素。
        // 之前这里直接返回 null，导致 coverage 恒为 1、needsPlate 恒为 false ——
        // DeepSeek 那种白色圆形图标就永远拿不到底板（用户看到的"圆角没生效"）。
        try
        {
            int w = (int)Math.Round(icon.Width), h = (int)Math.Round(icon.Height);
            if (w < 8 || h < 8) { w = 64; h = 64; }
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawImage(icon, new Rect(0, 0, w, h));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
        catch { return null; }
    }

    static BitmapSource? _launchpad;

    /// <summary>
    /// 启动台的图标：macOS 的 Launchpad 是一块浅银灰的圆角方块，里面 3×3 个更亮的圆角小格。
    /// </summary>
    public static BitmapSource Launchpad
    {
        get
        {
            if (_launchpad is not null) return _launchpad;
            const int size = 176;
            // 和其他图标同样大小（原来越过 0.07，用户要求统一）。
            // 区分度改由 3×3 格子的留白体现，外形尺寸和 app 图标一致。
            const double Inset = 0.0;
            double pad = size * Inset;
            double side = size - pad * 2;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                // 底板收进 pad，圆角按缩小后的边长算，保持同样的圆润度
                dc.PushClip(IconShape(new Rect(pad, pad, side, side), side));
                dc.DrawRectangle(new LinearGradientBrush(
                    Color.FromRgb(0xEE, 0xEF, 0xF3), Color.FromRgb(0xD2, 0xD4, 0xDB), 90), null,
                    new Rect(pad, pad, side, side));

                // 3×3 小格：占底板宽度的 46%，四周留白更多
                double cell = side * 0.155, gap = side * 0.085;
                double start = pad + (side - (cell * 3 + gap * 2)) / 2;
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        var rr = new Rect(start + c * (cell + gap), start + r * (cell + gap), cell, cell);
                        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
                            null, rr, cell * 0.3, cell * 0.3);
                    }
                }
                dc.Pop();
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return _launchpad = bitmap;
        }
    }
}

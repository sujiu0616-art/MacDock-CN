using System.Globalization;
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
    /// 底板规格：垫什么颜色的板 + 图标在底板上占多大。
    /// <see cref="Content"/> 是图标边长相对画布的比例：1.0 铺满，小于 1 四周留白，
    /// 大于 1 表示故意放大到出血（让圆角裁掉多余部分）。
    /// </summary>
    readonly record struct PlateSpec(Color Background, double Content)
    {
        /// <summary>纵向渐变的下端颜色；null 表示纯色底板。</summary>
        public Color? GradientBottom { get; init; }

        /// <summary>是否画白色玻璃板的细描边与内沿高光。</summary>
        public bool WhiteRim { get; init; }

        /// <summary>
        /// 是否画深色 / 彩色底板的细描边。<see cref="WhiteRim"/> 是给白板勾边的"比白底暗一圈"，
        /// 这条反过来是"比底板亮一圈"的 key line：底板一深，近黑的 Dock 板上只剩图形漂着。
        /// 几何与白板的描边完全同一条（同线宽、同内缩、同一套沿周长的明暗），只换灰度区间。
        /// </summary>
        public bool KeyLine { get; init; }
    }

    /// <summary>
    /// 深色底板：给白色 / 浅色图形图标（如 Dolby Vision）兜底，参考 Apple 的 System Dark 思路做纵向渐变
    /// （顶部略亮 #2F3036 → 底部略暗 #18191D），和白色底板的 White→#ECECEC 成对；放在近黑玻璃 Dock 上
    /// 仍靠 KeyLine 高光与纵向明暗分层，不会和板子糊成一块。
    /// </summary>
    static readonly Color DarkPlateTop = Color.FromRgb(0x2F, 0x30, 0x36);
    static readonly Color DarkPlateBottom = Color.FromRgb(0x18, 0x19, 0x1D);

    /// <summary>
    /// Apple 白色系图标的底色不是整块纯白。对 Apple 官方现行 1024px 图标取样：
    /// Photos、Apple Music、Files、Health、Safari 等都是顶部 #FFFFFF 向下过渡到
    /// 底部 #ECECEC 的极浅纵向渐变（AirPort Utility 这类图标仍是通体纯白）。
    /// HIG 不规定图标白底的具体色号，只建议纯色或渐变；这里取现行白色系的主流配方，
    /// 让白板在深色 Dock 上也有 Apple 那种从亮到柔和的层次，而不是一块发硬的 #FFFFFF。
    /// </summary>
    static readonly Color WhitePlateTop = Colors.White;
    static readonly Color WhitePlateBottom = Color.FromRgb(0xEC, 0xEC, 0xEC);

    static Brush WhitePlateBrush() => new LinearGradientBrush(WhitePlateTop, WhitePlateBottom, 90);

    // 描边逻辑按 Apple Liquid Glass 图标的路子：边缘是玻璃高光 + 底板自身的明暗，不是给每个图标
    // 另画一圈跟主题反色的“贴纸线”。同一套实测标尺（左上最亮、左下最暗）归一化到 0..1 后：
    //   白底/浅色板（同 Apple Music 白图标的实测）：外沿是一圈中性灰细线 + 内沿白倒角；
    //   深色/彩色/fill 板：外沿是一圈半透明白色玻璃高光（像光擦过玻璃边），不叠黑色暗影线。
    // 标尺、线宽比例与环形渐变画法都在 Core/RimStroke 里，玻璃板/灵动岛的描边也共用它（2026-12-19 统一）。

    /// <summary>底板上图标默认占的边长比例。</summary>
    const double PlateContent = 0.70;

    static PlateSpec White(double content = PlateContent) =>
        new(WhitePlateTop, content) { GradientBottom = WhitePlateBottom, WhiteRim = true };
    static PlateSpec Dark(double content = PlateContent) =>
        new(DarkPlateTop, content) { GradientBottom = DarkPlateBottom, KeyLine = true };

    /// <param name="hint">图标来源（exe 路径或自定义文件路径）。全站默认已经是统一白板，不再按来源查名单；
    /// 参数保留是为了调用方不必改签名。</param>
    /// <param name="style">
    /// 逐项覆盖，可带留白比例：<c>white</c> / <c>dark</c>（别名 <c>black</c>）/ <c>fill</c> / <c>raw</c> /
    /// <c>#RRGGBB</c>，后面可以跟 <c>:0.72</c> 这种内容比例，例如 <c>dark:0.7</c>、<c>#1A1A1D:1.1</c>。
    /// 有底板的样式（white / dark / 自定义色）和 <c>fill</c> 都带一圈细描边；只有 <c>raw</c> 不带 ——
    /// 它保留图标自己的透明背景，沿着裁切框画线等于给一团透明描了个方框。
    /// </param>
    /// <param name="dark">描边用深色还是浅色那一套；null = 跟随当前系统主题（<see cref="Theme.IsDark"/>）。</param>
    public static ImageSource? Squircle(ImageSource? icon, int size = 0, string? hint = null, string? style = null, bool? dark = null)
    {
        if (icon is null) return null;
        if (size <= 0) size = ShellItems.IconPixels;
        bool isDark = dark ?? Theme.IsDark;
        try
        {
            // 逐项指定优先：style 非空就用它，否则按 hint 查默认名单。
            // 这样异形图标是默认规则，个别图标可以在配置里单独改底色和留白。
            string s = style?.Trim().ToLowerInvariant() ?? "";
            if (s.Length > 0 && s != "auto")
            {
                var (kind, content) = SplitStyle(s);
                if (kind == "white") return AsPlate(icon, size, White(content), isDark);
                if (kind is "dark" or "black") return AsPlate(icon, size, Dark(content), isDark);
                if (kind == "fill") return AsFilled(icon, size, isDark);
                if (kind == "raw") return AsRaw(icon, size);
                if (kind.StartsWith('#') && TryParseColor(kind, out var custom)) return AsPlate(icon, size, new(custom, content) { KeyLine = true }, isDark);
            }
            // Global default for applications: one unified white squircle. Per-app overrides above
            // (fill / raw / dark / custom colour) still win when the user chooses them explicitly.
            return AsPlate(icon, size, White(), isDark);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Rounding an icon");
            return icon;
        }
    }

    /// <summary>拆 "white:0.72" → ("white", 0.72)。没写比例就用默认值。</summary>
    static (string Kind, double Content) SplitStyle(string style)
    {
        int colon = style.LastIndexOf(':');
        // "#RRGGBB" 里没有冒号，所以这里的冒号一定是比例分隔符
        if (colon > 0 && double.TryParse(style[(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && value > 0.1 && value < 1.6)
            return (style[..colon], value);
        return (style, PlateContent);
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

    /// <summary>
    /// 实色底板 + 缩放居中的图标。
    ///
    /// <c>spec.Content</c> 大于 1 时图标比画布还大，多出来的部分被圆角裁掉。
    /// </summary>
    static ImageSource AsPlate(ImageSource icon, int size, PlateSpec spec, bool dark)
    {
        double content = size * spec.Content;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(IconShape(new Rect(0, 0, size, size), size));
            Brush background = spec.GradientBottom is { } bottom
                ? new LinearGradientBrush(spec.Background, bottom, 90)
                : new SolidColorBrush(spec.Background);
            dc.DrawRectangle(background, null, new Rect(0, 0, size, size));

            // Min 而不是 Max：铺满的是"内容框"，不是画布本身
            double scale = Math.Min(content / icon.Width, content / icon.Height);
            double w = icon.Width * scale, h = icon.Height * scale;
            dc.DrawImage(icon, new Rect((size - w) / 2, (size - h) / 2, w, h));
            if (spec.WhiteRim) DrawWhitePlateRim(dc, new Rect(0, 0, size, size), dark);
            else if (spec.KeyLine)
            {
                DrawPlateGloss(dc, size);
                DrawKeyLine(dc, new Rect(0, 0, size, size), dark);
            }
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// Apple 图标底色带 System Light/Dark 式的柔和纵向渐变，不是一整块高饱和平涂：在深色/彩色/fill
    /// 底板上叠一层很轻的明暗（顶部叠一点白、底部压一点黑），让它们落在玻璃板上不那么“跳”。
    /// 白板本身已有 White→#ECECEC 的渐变，不走这条。
    /// </summary>
    static void DrawPlateGloss(DrawingContext dc, double size)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.46));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 0.54));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 0x00, 0x00, 0x00), 1));
        dc.DrawRectangle(brush, null, new Rect(0, 0, size, size));
    }

    /// <summary>
    /// 深色 / 彩色底板的细描边：一圈半透明玻璃高光。没有内沿高光带：白板那圈靠里的提亮是在描摹
    /// Apple Music 白图标玻璃倒角，深色板上没有对应的实测依据，不臆造。深浅模式都用白色高光，
    /// 只有强度不同（深色模式更亮，浅色模式更弱）。
    /// </summary>
    static void DrawKeyLine(DrawingContext dc, Rect plate, bool dark)
    {
        double side = Math.Min(plate.Width, plate.Height);
        double rim = RimStroke.RimWidth(side);
        double half = rim / 2;
        var rimRect = new Rect(plate.X + half, plate.Y + half,
            Math.Max(0, plate.Width - rim), Math.Max(0, plate.Height - rim));
        RimStroke.StrokeGradientRim(dc, IconShape(rimRect, Math.Max(0, side - rim)), rimRect, rim, angle => RimStroke.KeyLineInk(angle, dark));
    }

    /// <summary>
    /// 白色玻璃板的两层边缘：靠里一圈半透明白做内沿高光（顶部本来就是纯白，看不出来；
    /// 侧面和底部会把浅灰底提亮成 Apple Music 图标那种玻璃倒角），最外沿再压一圈
    /// 极细的环形渐变描边。线宽按画布边长走，128px 预览和 76px Dock 解码尺寸下都是约 1px 的成品观感。
    /// 外描边浅色模式用实测的中性灰，深色模式换更亮的冷灰（见 <see cref="RimStroke.WhiteShade"/>）。
    /// </summary>
    static void DrawWhitePlateRim(DrawingContext dc, Rect plate, bool dark)
    {
        double side = Math.Min(plate.Width, plate.Height);
        double rim = RimStroke.RimWidth(side);
        double bevel = RimStroke.BevelWidth(side);

        // 先画靠里的高光带，占据 [rim, rim + bevel]；再用外沿描边盖住 [0, rim]。
        double hi = rim + bevel / 2;
        var hiRect = new Rect(plate.X + hi, plate.Y + hi,
            Math.Max(0, plate.Width - hi * 2), Math.Max(0, plate.Height - hi * 2));
        var bevelPen = new Pen(new SolidColorBrush(Color.FromArgb(RimStroke.WhiteBevelAlpha, 0xFF, 0xFF, 0xFF)), bevel);
        dc.DrawGeometry(null, bevelPen, IconShape(hiRect, Math.Max(0, side - rim - bevel)));

        double half = rim / 2;
        var rimRect = new Rect(plate.X + half, plate.Y + half,
            Math.Max(0, plate.Width - rim), Math.Max(0, plate.Height - rim));
        RimStroke.StrokeGradientRim(dc, IconShape(rimRect, Math.Max(0, side - rim)), rimRect, rim, angle => RimStroke.WhiteShade(angle, dark));
    }

    /// <summary>
    /// 方形图标：吸自己的边缘色填满画布，再叠原图标，最后裁圆角。
    ///
    /// 关键在 **bleed**：填色矩形和图标都比画布大 4%，超出部分由圆角裁掉。
    /// 不这么做的话，图标边缘那一圈抗锯齿的半透明像素会落在画布内部，
    /// 和底下的填色叠出一条淡淡的缝 —— 看着就是"没有浑然一体"。
    /// 放大 4% 之后，裁切边界落在图标的实心区域里，边缘就是纯粹的同一种颜色。
    /// </summary>
    static ImageSource AsFilled(ImageSource icon, int size, bool dark)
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
            // 满幅的彩色板也要描边：否则全站只有白底的图标有轮廓（用户要求所有图标统一）。
            DrawPlateGloss(dc, size);
            DrawKeyLine(dc, new Rect(0, 0, size, size), dark);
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

    static readonly BitmapSource?[] _launchpad = new BitmapSource?[2];

    /// <summary>
    /// 启动台的图标：macOS 的 Launchpad 是一块浅银灰的圆角方块，里面 3×3 个更亮的圆角小格。
    /// 描边跟主题走（<paramref name="dark"/>，null = 跟随系统）。
    /// </summary>
    public static BitmapSource Launchpad(bool? dark = null)
    {
        bool isDark = dark ?? Theme.IsDark;
        int slot = isDark ? 1 : 0;
        if (_launchpad[slot] is { } cached) return cached;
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
                // White regular plate for the launcher too; the 3×3 grid is a muted blue-grey glyph,
                // so every visible app tile shares the same white outer silhouette.
                dc.DrawRectangle(WhitePlateBrush(), null, new Rect(pad, pad, side, side));

                // 3×3 小格：占底板宽度的 46%，四周留白更多
                double cell = side * 0.155, gap = side * 0.085;
                double start = pad + (side - (cell * 3 + gap * 2)) / 2;
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        var rr = new Rect(start + c * (cell + gap), start + r * (cell + gap), cell, cell);
                        dc.DrawGeometry(new LinearGradientBrush(
                            Color.FromRgb(0xA7, 0xB3, 0xC5), Color.FromRgb(0x87, 0x96, 0xAC), 90), null,
                            global::MacDock.Core.Squircle.Create(rr, cell * 0.3));
                    }
                }
                DrawWhitePlateRim(dc, new Rect(pad, pad, side, side), isDark);
                dc.Pop();
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return _launchpad[slot] = bitmap;
    }
}

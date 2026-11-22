using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 离屏渲染图标预览：<c>--icon-preview TARGET [TARGET…] [--style white] [--out DIR]</c>。
///
/// 调图标观感（底板颜色、留白、描边）时，改完必须真看一眼 ——
/// 启动台里换一次图标要重启外壳、还要靠肉眼在一屏 45 个图标里找，
/// 这里直接把"原图 → 处理后"渲染成 PNG，改一行代码就能对比。
///
/// 输出两个文件：<c>raw-*.png</c>（shell 解出来的原图）和 <c>squircle-*.png</c>（拼好的对照图）。
/// </summary>
internal static class IconPreview
{
    const int Cell = 128;        // 单个图标在对照图里的边长（等于启动台的渲染尺寸）
    const int Gap = 16;
    const int Padding = 16;

    public static int Run(IReadOnlyList<string> args)
    {
        var targets = new List<string>();
        string? style = null;
        string? outDir = null;
        bool rawHint = false;

        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--style" when i + 1 < args.Count: style = args[++i]; break;
                case "--out" when i + 1 < args.Count: outDir = args[++i]; break;
                // 不解析 .lnk：用来复现"Dock 固定项拿 lnk 名字当 hint"那条路
                case "--raw-hint": rawHint = true; break;
                default: targets.Add(args[i]); break;
            }
        }
        if (targets.Count == 0)
        {
            Out("usage: --icon-preview TARGET [TARGET…] [--style white|dark|fill|raw|#RRGGBB[:ratio]] [--out DIR]");
            return 2;
        }
        outDir ??= Path.Combine(Path.GetTempPath(), "MacDock-icon-preview");
        Directory.CreateDirectory(outDir);

        var rendered = new List<(string Name, BitmapSource? Icon)>();
        using var shortcuts = new LaunchpadModel.ShortcutTargets();
        foreach (var target in targets)
        {
            var raw = ShellItems.Icon(target);
            if (raw is null)
            {
                Out($"no shell icon: {target}");
                rendered.Add((Path.GetFileNameWithoutExtension(target), null));
                continue;
            }
            // 和启动台同一条路：图标从 .lnk 解（那才是它实际显示的），底板名单按快捷方式的目标判断
            string hint = rawHint
                ? target
                : target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? shortcuts.Target(target) ?? target
                    : target;
            Save(raw, Path.Combine(outDir, $"raw-{Path.GetFileNameWithoutExtension(target)}.png"));

            var icon = IconArt.Squircle(raw, Cell, hint, style) as BitmapSource;
            rendered.Add((Path.GetFileNameWithoutExtension(target), icon));
            Out($"{target} -> {(icon is null ? "failed" : $"{icon.PixelWidth}x{icon.PixelHeight}")} [hint {Path.GetFileName(hint)}]");
        }

        string sheet = Path.Combine(outDir, "squircle.png");
        Save(Sheet(rendered), sheet);
        Out($"preview: {sheet}");
        return 0;
    }

    /// <summary>把所有结果横着拼成一张对照图。</summary>
    static BitmapSource Sheet(List<(string Name, BitmapSource? Icon)> items)
    {
        int width = Padding * 2 + items.Count * Cell + (items.Count - 1) * Gap;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // 每格垫一块浅灰：白底图标不会和白纸糊在一起，透明区域也能看出来
            for (int i = 0; i < items.Count; i++)
            {
                double x = Padding + i * (Cell + Gap);
                var rect = new Rect(x, Padding, Cell, Cell);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF4)), null, rect);
                var icon = items[i].Icon;
                if (icon is not null) dc.DrawImage(icon, rect);
            }
        }
        var bitmap = new RenderTargetBitmap(width, Cell + Padding * 2, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>诊断用：把中间产物落盘（只在 --icon-preview 的调试路径上调用）。</summary>
    internal static void Dump(ImageSource? source, string path)
    {
        if (source is not BitmapSource bitmap) { Out($"dump skipped (not a bitmap): {path}"); return; }
        Save(bitmap, path);
        Out($"dump: {path}");
    }

    static void Out(string line) => Console.WriteLine(line);
}

using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 内置默认图标库里的一个应用：Windows / Microsoft 系统应用的 AUMID、默认图标样式与文件名别名。
/// Target 是它在 Dock / 启动台里的默认启动项（<c>shell:AppsFolder\&lt;AUMID&gt;</c>）。
/// </summary>
internal sealed record IconLibraryEntry(string Key, string Aumid, string Style, string[]? Aliases = null)
{
    public string Target => ShellItems.AppsFolder + Aumid;
}

/// <summary>
/// 内置默认图标库：25 个 Windows / Microsoft 系统应用按默认图标样式
/// （白色底板，Xbox 深色/黑色底板）预渲染成 256px PNG，浅色/深色主题各一份，嵌进程序作为
/// MacDock 的默认图标与默认 Dock 清单来源。不再依赖每台机器上 Windows 自己导出的系统图标。
///
/// 改了 IconArt 的底板/描边规则后要重新导出（Debug 构建）：
///   MacDock.exe --export-icon-library app\Icons
/// 导出产物是 <c>Icons\&lt;key&gt;.light.png</c> / <c>Icons\&lt;key&gt;.dark.png</c>，同时生成一张预览拼图。
/// </summary>
internal static class IconLibrary
{
    public const int Pixels = 256;

    // 顺序就是默认 Dock 清单里的顺序（Start 按钮由 DefaultApps 放在最前面）。
    public static readonly IReadOnlyList<IconLibraryEntry> Entries =
    [
        new("settings", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "white"),
        new("file-explorer", "Microsoft.Windows.Explorer", "white"),
        new("terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "white"),
        new("click-to-do", "MicrosoftWindows.Client.CoreAI_cw5n1h2txyewy!ClickToDoApp", "white"),
        new("get-started", "MicrosoftWindows.Client.CBS_cw5n1h2txyewy!WebExperienceHost", "white"),
        new("security", "Microsoft.SecHealthUI_8wekyb3d8bbwe!SecHealthUI", "white"),
        new("backup", "MicrosoftWindows.Client.CBS_cw5n1h2txyewy!WindowsBackup", "white"),
        new("wsl", "Microsoft.WSL", "white"),
        new("paint", "Microsoft.Paint_8wekyb3d8bbwe!App", "white"),
        new("calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "white"),
        new("notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "white"),
        new("snipping-tool", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", "white"),
        new("sound-recorder", "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App", "white"),
        new("media-player", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "white"),
        new("clock", "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App", "white"),
        new("weather", "Microsoft.BingWeather_8wekyb3d8bbwe!App", "white"),
        new("camera", "Microsoft.WindowsCamera_8wekyb3d8bbwe!App", "white"),
        new("edge", "MSEdge", "white", ["msedge.exe", "Microsoft Edge"]),
        new("store", "Microsoft.WindowsStore_8wekyb3d8bbwe!App", "white"),
        new("xbox", "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App", "dark"),
        new("game-bar", "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App", "white"),
        new("journal", "Microsoft.MicrosoftJournal_8wekyb3d8bbwe!App", "white"),
        new("whiteboard", "Microsoft.Whiteboard_8wekyb3d8bbwe!Whiteboard", "white"),
        new("dev-home", "Microsoft.Windows.DevHome_8wekyb3d8bbwe!App", "white"),
        new("solitaire", "Microsoft.MicrosoftSolitaireCollection_8wekyb3d8bbwe!App", "white"),
    ];

    static readonly ConcurrentDictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 默认外观（没有显式 IconStyle / auto）用图标库里预渲染的那张；显式样式与库里烘焙的样式一致时
    /// 也复用；用户改成别的样式（深色/吸色/保持原样/自定义留白）就返回 null，交给 IconArt 现算。
    /// </summary>
    public static ImageSource? For(string? target, string? hint, string? style, bool dark)
    {
        var entry = Find(target, hint);
        if (entry is null || !StyleAllows(entry, style)) return null;
        return Load(entry.Key, dark);
    }

    public static IconLibraryEntry? Find(string? target, string? hint) =>
        ByText(target) ?? ByText(hint);

    static IconLibraryEntry? ByText(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        var text = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
        if (text.StartsWith(ShellItems.AppsFolder, StringComparison.OrdinalIgnoreCase))
            text = text[ShellItems.AppsFolder.Length..];
        // 裸 AUMID（含 ! 或 Microsoft.Windows.Explorer / Microsoft.WSL / MSEdge 这种不带路径的）
        if (!text.Contains('\\') && !text.Contains('/'))
        {
            foreach (var entry in Entries)
                if (string.Equals(text, entry.Aumid, StringComparison.OrdinalIgnoreCase)) return entry;
        }
        var file = Path.GetFileName(text);
        if (file.Length == 0) return null;
        var stem = Path.GetFileNameWithoutExtension(file);
        foreach (var entry in Entries)
        {
            if (entry.Aliases is null) continue;
            foreach (var alias in entry.Aliases)
                if (string.Equals(file, alias, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(stem, alias, StringComparison.OrdinalIgnoreCase))
                    return entry;
        }
        return null;
    }

    static bool StyleAllows(IconLibraryEntry entry, string? style)
    {
        var s = style?.Trim().ToLowerInvariant() ?? "";
        if (s.Length == 0 || s == "auto") return true;
        return string.Equals(s, entry.Style, StringComparison.OrdinalIgnoreCase);
    }

    static BitmapSource? Load(string key, bool dark)
    {
        string id = key + (dark ? ".dark" : ".light");
        return Cache.GetOrAdd(id, _ =>
        {
            try
            {
                string resource = $"MacDock.Icons.{key}.{(dark ? "dark" : "light")}.png";
                using var stream = typeof(IconLibrary).Assembly.GetManifestResourceStream(resource);
                if (stream is null)
                {
                    Log.Info($"IconLibrary: missing resource {resource}");
                    return null;
                }
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                frame.Freeze();
                return frame;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"IconLibrary: loading {key}");
                return null;
            }
        });
    }

    /// <summary>把 25 个系统应用的浅/深色图标按默认样式导出到目录，并生成预览拼图。返回失败条目数。</summary>
    public static int Export(string outDir)
    {
        Directory.CreateDirectory(outDir);
        int failed = 0;
        var rendered = new List<(IconLibraryEntry Entry, BitmapSource? Light, BitmapSource? Dark)>();
        foreach (var entry in Entries)
        {
            var raw = ShellItems.Icon(entry.Target, Pixels);
            BitmapSource? light = null, dark = null;
            if (raw is null)
            {
                failed++;
                Console.WriteLine($"missing shell icon: {entry.Key} ({entry.Target})");
            }
            else
            {
                light = IconArt.Squircle(raw, Pixels, entry.Target, entry.Style, dark: false) as BitmapSource;
                dark = IconArt.Squircle(raw, Pixels, entry.Target, entry.Style, dark: true) as BitmapSource;
                if (light is null || dark is null)
                {
                    failed++;
                    Console.WriteLine($"render failed: {entry.Key}");
                }
                else
                {
                    Save(light, Path.Combine(outDir, $"{entry.Key}.light.png"));
                    Save(dark, Path.Combine(outDir, $"{entry.Key}.dark.png"));
                    Console.WriteLine($"ok {entry.Key} [{entry.Style}]");
                }
            }
            rendered.Add((entry, light, dark));
        }
        string preview = Path.Combine(outDir, "preview.png");
        Save(PreviewSheet(rendered), preview);
        Console.WriteLine($"preview: {preview}");
        return failed;
    }

    static BitmapSource PreviewSheet(IReadOnlyList<(IconLibraryEntry Entry, BitmapSource? Light, BitmapSource? Dark)> items)
    {
        const int cell = 96, gap = 12, pad = 20, label = 22, cols = 5;
        int rows = (items.Count + cols - 1) / cols;
        int rowH = label + cell * 2 + gap + 16;
        int width = pad * 2 + cols * cell + (cols - 1) * gap;
        int height = pad * 2 + rows * rowH;
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x24, 0x26, 0x2C)), null, new System.Windows.Rect(0, 0, width, height));
            for (int i = 0; i < items.Count; i++)
            {
                int col = i % cols, row = i / cols;
                double x = pad + col * (cell + gap);
                double y = pad + row * rowH;
                var text = new System.Windows.Media.FormattedText(items[i].Entry.Key,
                    System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Segoe UI"), 12, Brushes.White, 1.0);
                dc.DrawText(text, new System.Windows.Point(x, y));
                var lightRect = new System.Windows.Rect(x, y + label, cell, cell);
                var darkRect = new System.Windows.Rect(x, y + label + cell + 6, cell, cell);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF4)), null, lightRect);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x12, 0x13, 0x1A)), null, darkRect);
                if (items[i].Light is { } l) dc.DrawImage(l, lightRect);
                if (items[i].Dark is { } d) dc.DrawImage(d, darkRect);
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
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
}

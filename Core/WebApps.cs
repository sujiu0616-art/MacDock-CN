using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacDock.Core;

/// <summary>
/// 网页应用：添加到启动台时保存 名称 + 网址，首次添加联网抓一次网站图标并缓存；
/// 点击时用 Chrome/Edge 的 <c>--app=URL</c> 打开无地址栏独立窗口（没有 Chrome/Edge 时退回默认浏览器）。
/// 图标缓存放在数据目录 <c>web-icons/&lt;hash&gt;.png</c>；抓取失败或离线时用首字母色块兜底并同样缓存。
/// </summary>
internal static class WebApps
{
    public const string WebAppScheme = "webapp:";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 MacDock");
        return client;
    }

    public static string CacheFolder => Path.Combine(AppPaths.Home, "web-icons");

    /// <summary>规范化用户输入的网址：补 https://，只接受 http/https。</summary>
    public static bool TryNormalizeUrl(string? input, out string url)
    {
        url = "";
        string text = (input ?? "").Trim();
        if (text.Length == 0) return false;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;
        url = uri.AbsoluteUri;
        return true;
    }

    public static bool SameUrl(string? a, string? b)
    {
        if (!TryNormalizeUrl(a, out string na) || !TryNormalizeUrl(b, out string nb)) return false;
        if (!Uri.TryCreate(na, UriKind.Absolute, out var ua) || !Uri.TryCreate(nb, UriKind.Absolute, out var ub)) return false;
        if (!string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase)) return false;
        if (ua.Port != ub.Port) return false;
        return string.Equals(ua.AbsolutePath.TrimEnd('/'), ub.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            && string.Equals(ua.Query, ub.Query, StringComparison.Ordinal);
    }

    /// <summary>老版本 Dock 网页应用用 Target=浏览器 + Arguments="--app=URL"；新条目用 Url 字段。</summary>
    public static string? UrlOf(DockItemConfig item)
    {
        if (!string.IsNullOrWhiteSpace(item.Url)) return TryNormalizeUrl(item.Url, out var u) ? u : item.Url.Trim();
        string? args = item.Arguments;
        if (string.IsNullOrWhiteSpace(args)) return null;
        var match = Regex.Match(args, @"(?:^|\s)--app=(?:""([^""]+)""|(\S+))", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        string raw = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return TryNormalizeUrl(raw, out var normalized) ? normalized : raw;
    }

    public static string IconPathFor(string url)
    {
        string normalized = TryNormalizeUrl(url, out var n) ? n : url.Trim();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized.ToLowerInvariant()));
        return Path.Combine(CacheFolder, Convert.ToHexString(hash, 0, 8).ToLowerInvariant() + ".png");
    }

    static IEnumerable<string> ChromeCandidates()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "Application", "chrome.exe");
    }

    static IEnumerable<string> EdgeCandidates()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe");
    }

    public static string? FindBrowser() => ChromeCandidates().Concat(EdgeCandidates()).FirstOrDefault(File.Exists);

    /// <summary>按名称（chrome / edge）或显式 exe 路径查找浏览器；找不到返回 null。</summary>
    internal static string? FindBrowserByName(string preference)
    {
        string p = (preference ?? "").Trim().Trim('"');
        if (p.Length == 0) return null;
        if (p.Equals("chrome", StringComparison.OrdinalIgnoreCase)) return ChromeCandidates().FirstOrDefault(File.Exists);
        if (p.Equals("edge", StringComparison.OrdinalIgnoreCase)) return EdgeCandidates().FirstOrDefault(File.Exists);
        try { if (File.Exists(p)) return Path.GetFullPath(p); } catch { }
        return null;
    }

    public static void Open(string url)
    {
        if (!TryNormalizeUrl(url, out string normalized)) return;
        string? browser = FindBrowser();
        if (browser is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo(browser)
                {
                    UseShellExecute = false,
                    Arguments = $"--app=\"{normalized}\" --window-size=1280,880",
                })?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Opening web app with {browser}");
            }
        }
        try
        {
            Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Opening web app URL {normalized}");
        }
    }

    /// <summary>
    /// 首次添加时联网抓一次网站图标并落盘缓存；已有缓存直接复用。
    /// 抓不到（无网络、站点没有图标、格式不认识）时生成首字母色块 PNG 兜底。
    /// 可能耗时数秒，调用方应放在后台线程并提示用户正在获取。
    /// </summary>
    public static string EnsureIcon(string name, string url)
    {
        string path = IconPathFor(url);
        string marker = path + ".fallback";
        try
        {
            // 带 .fallback 标记的是之前抓不到时落的色块：下次再试一次真图标，别让它永久占位。
            if (File.Exists(path) && new FileInfo(path).Length > 0 && !File.Exists(marker)) return path;
            Directory.CreateDirectory(CacheFolder);
            byte[]? png = TryFetchSiteIcon(url);
            if (png is null)
            {
                WriteFallbackIcon(name, url, path, marker);
                return path;
            }
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, png);
            File.Move(tmp, path, overwrite: true);
            if (File.Exists(marker)) File.Delete(marker);
            Log.Info($"WebApp: cached icon for {url}");
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Caching web icon for {url}");
            WriteFallbackIcon(name, url, path, marker);
        }
        return path;
    }

    static void WriteFallbackIcon(string name, string url, string path, string marker)
    {
        try
        {
            Directory.CreateDirectory(CacheFolder);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, RenderLetterIcon(name, url));
            File.Move(tmp, path, overwrite: true);
            File.WriteAllText(marker, "");
            Log.Info($"WebApp: fallback icon for {url}");
        }
        catch (Exception inner) { Log.Error(inner, $"Writing fallback web icon for {url}"); }
    }

    public static void DeleteCachedIcon(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Path.GetFullPath(path);
            string cache = Path.GetFullPath(CacheFolder) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(cache, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(full)) File.Delete(full);
            string marker = full + ".fallback";
            if (File.Exists(marker)) File.Delete(marker);
            Icons.Forget(full);
        }
        catch (Exception ex) { Log.Error(ex, $"Deleting web icon {path}"); }
    }

    static byte[]? TryFetchSiteIcon(string url)
    {
        if (!TryNormalizeUrl(url, out string normalized) || !Uri.TryCreate(normalized, UriKind.Absolute, out var pageUri)) return null;
        var candidates = new List<(int Score, Uri Uri)>();
        long deadline = Environment.TickCount64 + 6500;
        int Remaining(int max) => (int)Math.Min(max, Math.Max(0, deadline - Environment.TickCount64));

        // 1. 读页面 HTML 里的 icon / apple-touch-icon 链接，优先大尺寸图标
        try
        {
            byte[] html = Download(pageUri, 512 * 1024, Math.Max(250, Remaining(3_500)), textOnly: true);
            string text = Encoding.UTF8.GetString(html);
            foreach (Match tag in Regex.Matches(text, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
            {
                string s = tag.Value;
                string rel = Attr(s, "rel")?.ToLowerInvariant() ?? "";
                if (!rel.Contains("icon", StringComparison.Ordinal)) continue;
                string? href = Attr(s, "href");
                if (string.IsNullOrWhiteSpace(href)) continue;
                if (!Uri.TryCreate(pageUri, href.Trim(), out var iconUri)) continue;
                if (iconUri.Scheme is not ("http" or "https")) continue;
                int score = rel.Contains("apple-touch-icon", StringComparison.Ordinal) ? 30 : 10;
                string sizes = Attr(s, "sizes") ?? "";
                var m = Regex.Match(sizes, @"(\d+)\s*x\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int px)) score += Math.Min(px, 512) / 8;
                candidates.Add((score, iconUri));
            }
        }
        catch (Exception ex) { Log.Info($"WebApp: no HTML icon metadata for {url}: {ex.Message}"); }

        // 2. 常见默认位置兜底
        foreach (var candidate in new[] { "/apple-touch-icon.png", "/apple-touch-icon-precomposed.png", "/favicon.ico" })
        {
            if (Uri.TryCreate(pageUri, candidate, out var iconUri)) candidates.Add((0, iconUri));
        }

        foreach (var (_, iconUri) in candidates.OrderByDescending(c => c.Score).GroupBy(c => c.Uri.AbsoluteUri).Select(g => g.First()))
        {
            try
            {
                int left = Remaining(3_000);
                if (left < 200) break;
                byte[] bytes = Download(iconUri, 2 * 1024 * 1024, left, textOnly: false);
                if (TryNormalizeImage(bytes) is { } png) return png;
            }
            catch (Exception ex) { Log.Info($"WebApp: icon candidate failed {iconUri}: {ex.Message}"); }
        }
        return null;
    }

    static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\b{Regex.Escape(name)}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
    }

    static byte[] Download(Uri uri, int maxBytes, int timeoutMs, bool textOnly)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = Http.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.EnsureSuccessStatusCode();
        if (textOnly && response.Content.Headers.ContentType?.MediaType is { } mt
            && !mt.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && !mt.Contains("html", StringComparison.OrdinalIgnoreCase))
            return [];
        using var stream = response.Content.ReadAsStream(cts.Token);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        while (true)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            if (ms.Length + read > maxBytes) break;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    static byte[]? TryNormalizeImage(byte[] raw)
    {
        if (raw.Length == 0) return null;
        try
        {
            using var input = new MemoryStream(raw);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            BitmapSource source = decoder.Frames[0];
            if (source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;

            // 统一成 256×256 透明画布内等比居中（保持原图，不拉伸），后续走 IconArt 的 raw 圆角裁切。
            const int size = 256;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                double scale = Math.Min((double)size / source.PixelWidth, (double)size / source.PixelHeight);
                double w = source.PixelWidth * scale, h = source.PixelHeight * scale;
                dc.DrawImage(source, new Rect((size - w) / 2, (size - h) / 2, w, h));
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static byte[] RenderLetterIcon(string name, string url)
    {
        const int size = 256;
        string label = (string.IsNullOrWhiteSpace(name) ? url : name).Trim();
        string letter = label.Length > 0 ? label[..1].ToUpperInvariant() : "?";
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && string.IsNullOrWhiteSpace(name))
            letter = uri.Host.Length > 0 ? uri.Host[..1].ToUpperInvariant() : letter;

        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(label);
        double hue = Math.Abs(hash % 360);
        Color top = FromHsl(hue, 0.58, 0.54);
        Color bottom = FromHsl((hue + 28) % 360, 0.60, 0.38);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(top, bottom, 90), null, new Rect(0, 0, size, size));
            var typeface = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI, Microsoft YaHei"),
                FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var text = new FormattedText(letter, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface,
                150, Brushes.White, 1.0);
            dc.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2 - 8));
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = l - c / 2;
        double r, g, b;
        if (h < 60) (r, g, b) = (c, x, 0);
        else if (h < 120) (r, g, b) = (x, c, 0);
        else if (h < 180) (r, g, b) = (0, c, x);
        else if (h < 240) (r, g, b) = (0, x, c);
        else if (h < 300) (r, g, b) = (x, 0, c);
        else (r, g, b) = (c, 0, x);
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}

using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace MacDock.Core;

internal enum UpdateStatus { UpToDate, Available, Failed }

internal sealed record UpdateInfo(string Version, string Url, string? Sha256, string Notes);

internal sealed record UpdateCheckResult(UpdateStatus Status, UpdateInfo? Update, string? Error)
{
    public static UpdateCheckResult Failed(string error) => new(UpdateStatus.Failed, null, error);
}

/// <summary>
/// 软件更新检查与安装（GitHub Releases）：
///   · 优先读 Release 附件里的 latest.json（version / url / sha256 / notes），
///     URL 走 releases/latest/download 重定向，不消耗 GitHub API 配额；
///   · 旧版本 Release 没有 latest.json 时退回 GitHub API 的 releases/latest；
///   · 下载安装包校验 SHA-256，然后静默启动 Inno Setup 安装并退出当前进程，
///     安装器通过 /RELAUNCH=1 在安装完成后重新拉起 MacDock。
/// </summary>
internal static class UpdateChecker
{
    const string ApiUrl = "https://api.github.com/repos/sujiu0616-art/MacDock-CN/releases/latest";
    const int CacheMinutes = 10;

    static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(10));
    static readonly HttpClient DownloadHttp = CreateClient(Timeout.InfiniteTimeSpan);

    static UpdateCheckResult? _cached;
    static DateTimeOffset _cachedAt;

    static HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, AutomaticDecompression = System.Net.DecompressionMethods.All };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"{AppInfo.Name}/{AppInfo.Version}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        return client;
    }

    /// <summary>最近一次检查结果（10 分钟内有效），供设置页打开时直接显示。</summary>
    public static UpdateCheckResult? Cached
    {
        get
        {
            lock (Http)
            {
                if (_cached is null || DateTimeOffset.UtcNow - _cachedAt > TimeSpan.FromMinutes(CacheMinutes)) return null;
                return _cached;
            }
        }
    }

    public static async Task<UpdateCheckResult> CheckAsync(bool force = false, CancellationToken token = default)
    {
        if (!force && Cached is { } cached) return cached;
        UpdateCheckResult result;
        try
        {
            UpdateInfo? info = null;
            for (int attempt = 0; attempt < 2 && info is null; attempt++)
            {
                if (attempt > 0) await Task.Delay(700, token).ConfigureAwait(false);
                info = await TryManifestAsync(token).ConfigureAwait(false)
                       ?? await TryApiAsync(token).ConfigureAwait(false);
            }
            if (info is null) result = UpdateCheckResult.Failed(Loc.T("Unable to get update information"));
            else if (IsNewer(info.Version, AppInfo.Version)) result = new UpdateCheckResult(UpdateStatus.Available, info, null);
            else result = new UpdateCheckResult(UpdateStatus.UpToDate, null, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 窗口关闭/用户取消：不要把「已取消」当成失败缓存下来。
            throw;
        }
        catch (OperationCanceledException)
        {
            result = UpdateCheckResult.Failed(Loc.T("Request timed out"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Checking for updates");
            result = UpdateCheckResult.Failed(ex.Message);
        }
        lock (Http)
        {
            _cached = result;
            _cachedAt = DateTimeOffset.UtcNow;
        }
        return result;
    }

    static async Task<UpdateInfo?> TryManifestAsync(CancellationToken token)
    {
        try
        {
            string json = await Http.GetStringAsync(AppInfo.LatestManifestUrl, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string version = Str(root, "version");
            string url = Str(root, "url");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) return null;
            return new UpdateInfo(NormalizeVersion(version), url, NullIfEmpty(Str(root, "sha256")), Str(root, "notes"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Info($"Update: latest.json unavailable ({ex.Message}), trying GitHub API");
            return null;
        }
    }

    static async Task<UpdateInfo?> TryApiAsync(CancellationToken token)
    {
        try
        {
            string json = await Http.GetStringAsync(ApiUrl, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
            string tag = Str(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string? assetUrl = null, sha = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = Str(asset, "name");
                    if (!name.StartsWith("MacDock-Setup-", StringComparison.OrdinalIgnoreCase)
                        || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    assetUrl = Str(asset, "browser_download_url");
                    string? digest = NullIfEmpty(Str(asset, "digest"));
                    if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        sha = digest["sha256:".Length..];
                    if (!string.IsNullOrWhiteSpace(assetUrl)) break;
                }
            }
            if (string.IsNullOrWhiteSpace(assetUrl)) return null;
            return new UpdateInfo(NormalizeVersion(tag), assetUrl, sha, Str(root, "body"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Info($"Update: GitHub API unavailable ({ex.Message})");
            return null;
        }
    }

    static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    static string NormalizeVersion(string value) => value.Trim().TrimStart('v', 'V');

    internal static bool IsNewer(string? candidate, string? current)
    {
        if (!TryVersion(candidate, out var a) || !TryVersion(current, out var b))
            return false;
        return a > b;
    }

    static bool TryVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = NormalizeVersion(text);
        int cut = s.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) s = s[..cut];
        if (!Version.TryParse(s, out var parsed)) return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    /// <summary>下载安装包并校验 SHA-256；<paramref name="progress"/> 报告 0..1（未知总长时报告 -1）。</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(info.Sha256))
            throw new InvalidOperationException(Loc.T("The update manifest is missing a SHA-256 checksum"));
        Directory.CreateDirectory(Path.Combine(AppPaths.Home, "updates"));
        string safeVersion = string.Concat(info.Version.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));
        string path = Path.Combine(AppPaths.Home, "updates", $"MacDock-Setup-{safeVersion}.exe");
        string part = path + ".part";
        // 只保留当前要下载/启动的那一份安装包，清掉以前版本留下的约 50MB/份的缓存（运行中或被占用的跳过）。
        PruneOldUpdateFiles(Path.GetDirectoryName(path) ?? Path.Combine(AppPaths.Home, "updates"), path, TimeSpan.FromHours(1));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        token = deadline.Token;
        try
        {
            using (var response = await DownloadHttp.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? -1;
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                byte[] buffer = new byte[81920];
                long received = 0;
                while (true)
                {
                    int read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read <= 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    received += read;
                    progress?.Report(total > 0 ? Math.Clamp((double)received / total, 0, 1) : -1);
                }
            }
            string actual;
            await using (var file = File.OpenRead(part))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)).ToLowerInvariant();
            if (!string.Equals(actual, info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("SHA-256 mismatch (expected {0}, actual {1})", info.Sha256, actual));
            File.Move(part, path, overwrite: true);
            Log.Info($"Update: downloaded {path} ({new FileInfo(path).Length} bytes)");
            return path;
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch (Exception) { /* ignore */ }
            throw;
        }
    }

    /// <summary>
    /// 清理 updates 目录里旧的更新安装包和超过 <paramref name="partMinAge"/> 的残留 .part 文件。
    /// 只碰该专用目录下以 MacDock-Setup- 开头的文件；<paramref name="keepPath"/> 当前目标保留。
    /// </summary>
    internal static int PruneOldUpdateFiles(string folder, string keepPath, TimeSpan partMinAge)
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(folder)) return 0;
            string rootFull = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string keepFull = Path.GetFullPath(keepPath);
            foreach (string file in Directory.GetFiles(folder))
            {
                string full;
                try { full = Path.GetFullPath(file); } catch { continue; }
                if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(full, keepFull, StringComparison.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileName(full);
                if (!name.StartsWith("MacDock-Setup-", StringComparison.OrdinalIgnoreCase)) continue;
                bool oldExe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                bool stalePart = name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                                 && DateTime.UtcNow - File.GetLastWriteTimeUtc(full) > partMinAge;
                if (!oldExe && !stalePart) continue;
                try
                {
                    File.Delete(full);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 被占用（例如安装器正在运行）或没权限：跳过，下次下载再试
                }
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Update: pruning old update files failed ({ex.Message})");
        }
        if (removed > 0) Log.Info($"Update: pruned {removed} old update file(s)");
        return removed;
    }

    /// <summary>启动已下载的 Inno 安装包（静默、关闭旧进程、安装完成后经 /RELAUNCH=1 拉起）。调用方随后退出当前进程。</summary>
    public static bool TryStartInstaller(string setupPath, out string error)
    {
        error = "";
        if (AutoStart.IsDevBuild)
        {
            error = Loc.T("Dev builds do not install updates automatically");
            return false;
        }
        try
        {
            if (!Authenticode.VerifyUpdatePackage(setupPath, out string signError))
            {
                error = Loc.T("The update package signature could not be verified: {0}", signError);
                Log.Error(new InvalidOperationException(signError), "Verifying the downloaded update installer");
                return false;
            }
            string dir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
            string args = "/SILENT /CLOSEAPPLICATIONS /NORESTART /RELAUNCH=1";
            if (dir.Length > 0) args += $" /DIR=\"{dir.TrimEnd('\\')}\"";
            Process.Start(new ProcessStartInfo(setupPath)
            {
                UseShellExecute = true,
                Arguments = args,
                WorkingDirectory = dir,
                Verb = "open",
            })?.Dispose();
            Log.Info($"Update: starting installer {setupPath} {args}");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Error(ex, "Starting the downloaded update installer");
            return false;
        }
    }
}

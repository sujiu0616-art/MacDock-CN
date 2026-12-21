using System.Diagnostics;
using System.Windows.Media;

namespace MacDock.Core;

internal enum DockItemKind { App, Separator }

internal sealed class DockItem
{
    DockItem()
    {
        Kind = DockItemKind.Separator;
        Config = new DockItemConfig();
        Identity = AppIdentity.None;
    }

    /// <summary>这一项图标用的样式 / 自定义图标文件：深浅色切换后 <see cref="ReloadIcon"/> 要按原样重画。</summary>
    readonly string? _style;
    readonly string? _iconPath;

    /// <summary>A pinned item from the configuration.</summary>
    /// <param name="config">配置里的那一项。</param>
    /// <param name="app">
    /// 这条应用的设置（<see cref="DockConfig.AppOverrides"/>）：图标、登录时启动、以管理员运行。
    /// 它优先于固定项自己的旧字段 —— 启动台里设的值只进这里，不动固定项，但两边都按它生效。
    /// </param>
    public DockItem(DockItemConfig config, AppOverride? app = null)
    {
        Kind = DockItemKind.App;
        Pinned = true;
        Config = config;
        if (StartMenu.IsTarget(config.Target))
        {
            IsStart = true;
            Icon = StartMenu.Icon;
            Identity = AppIdentity.None; // no window ever belongs to it
            if (string.IsNullOrWhiteSpace(config.Name)) config.Name = "Start";
            return;
        }
        var webUrl = WebApps.UrlOf(config);
        if (webUrl is not null)
        {
            WebUrl = webUrl;
            Identity = AppIdentity.None; // 浏览器窗口不属于这条固定项
            _style = app?.IconStyle ?? config.IconStyle;
            _iconPath = app?.IconPath ?? config.IconPath;
            if (string.IsNullOrWhiteSpace(config.Name))
                config.Name = Uri.TryCreate(webUrl, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : webUrl;
            Icon = LoadWebIcon(webUrl, _iconPath, _style);
            return;
        }
        var expanded = Environment.ExpandEnvironmentVariables(config.Target);
        IsFolder = Directory.Exists(expanded);
        var style = app?.IconStyle ?? config.IconStyle;
        var iconPath = app?.IconPath ?? config.IconPath;
        _style = style;
        _iconPath = iconPath;
        Identity = IsFolder ? AppIdentity.None : AppIdentity.FromTarget(config.Target); // a folder owns no windows
        // 和启动台用同一个 hint（解析后的 exe/AUMID）：同一个 .lnk 在 Dock 和启动台才会得到同一张图标。
        Icon = !string.IsNullOrWhiteSpace(iconPath)
            ? Icons.FromFile(iconPath, style)
            : Icons.For(config.Target, style, hint: Identity.ExePath ?? Identity.Aumid ?? config.Target);
        // 应用级偏好优先，其次固定项的旧字段：这样"登录时启动 / 以管理员运行"不再依赖是否固定在 Dock 里
        RunAsAdmin = app?.RunAsAdmin ?? config.RunAsAdmin;
        OpenAtStart = app?.OpenAtStart ?? config.OpenAtStart;
        if (IsFolder && string.IsNullOrWhiteSpace(config.Name))
        {
            config.Name = ShellItems.DisplayName(config.Target) ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(expanded));
        }
        else if (string.IsNullOrWhiteSpace(config.Name))
        {
            // A bare program is named by its file description ("Paint"), not by its file name ("mspaint").
            config.Name = config.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(config.Target)
                ? ResolveName(Identity, Path.GetFileNameWithoutExtension(config.Target))
                : ShellItems.DisplayName(config.Target) ?? Path.GetFileNameWithoutExtension(config.Target);
        }
    }

    /// <summary>A running app that is not pinned: shown after the separator while it has windows.</summary>
    public DockItem(TrackedWindow window)
    {
        Kind = DockItemKind.App;
        Identity = window.Identity;
        var appsFolderTarget = window.Identity.Aumid is { } aumid ? ShellItems.AppsFolder + aumid : null;
        bool registered = appsFolderTarget is not null && ShellItems.Exists(appsFolderTarget);
        var target = registered ? appsFolderTarget! : window.Identity.ExePath ?? "";

        Config = new DockItemConfig { Target = target, Name = ResolveName(window.Identity, window.Title) };
        Icon = target.Length > 0 ? Icons.For(target) : null;
        Presence = 0; // grows in
    }

    public static DockItem CreateSeparator() => new() { Presence = 0, TargetPresence = 0 };

    /// <summary>The Recycle Bin at the end of the dock.</summary>
    public static DockItem CreateTrash()
    {
        var item = new DockItem(trash: true);
        item.Icon = ShellItems.Icon(RecycleBin.ShellPath);
        return item;
    }

    DockItem(bool trash)
    {
        Kind = DockItemKind.App;
        IsTrash = trash;
        Config = new DockItemConfig { Name = Loc.T("Recycle Bin"), Target = RecycleBin.ShellPath };
        Identity = AppIdentity.None;
    }

    public DockItemKind Kind { get; }
    public bool Pinned { get; }
    /// <summary>网页应用（Dock 里点击按浏览器 --app 打开；Identity 不属于任何窗口）。</summary>
    public string? WebUrl { get; }
    public bool IsWebApp => WebUrl is not null;
    /// <summary>A placeholder that opens a gap while something is dragged over the dock.</summary>
    public bool IsGhost { get; set; }
    /// <summary>The Start menu button rather than an app.</summary>
    public bool IsStart { get; }
    /// <summary>A folder shown as a stack, right of the running apps.</summary>
    public bool IsFolder { get; }
    /// <summary>The Recycle Bin.</summary>
    public bool IsTrash { get; }
    /// <summary>点它时以管理员身份启动（应用级设置优先，见构造函数的 <c>app</c> 参数）。</summary>
    public bool RunAsAdmin { get; }
    /// <summary>登录时（MacDock 自启动）把这个应用拉起来，跟它是否固定在 Dock 里无关。</summary>
    public bool OpenAtStart { get; }
    public DockItemConfig Config { get; }
    public AppIdentity Identity { get; }
    public string Name => Config.Name;
    public string Target => Config.Target;
    public ImageSource? Icon { get; set; }

    /// <summary>
    /// 系统深浅色切换后按新主题重画图标：描边取色跟主题走（<see cref="IconArt"/>），
    /// 缓存的图标是旧主题那份。只在后台线程调用，由 <c>DockWindow</c> 在切主题时触发。
    /// </summary>
    public void ReloadIcon()
    {
        if (Kind == DockItemKind.Separator || IsTrash) return;
        if (IsStart) { Icon = StartMenu.Icon; return; }
        if (IsWebApp) { Icon = LoadWebIcon(WebUrl!, _iconPath, _style); return; }
        var target = Config.Target;
        Icon = !string.IsNullOrWhiteSpace(_iconPath)
            ? Icons.FromFile(_iconPath, _style)
            : target.Length > 0 ? Icons.For(target, _style, hint: Identity.ExePath ?? Identity.Aumid ?? target) : null;
    }

    static ImageSource? LoadWebIcon(string url, string? iconPath, string? style)
    {
        string path = !string.IsNullOrWhiteSpace(iconPath) ? iconPath! : WebApps.IconPathFor(url);
        if (!File.Exists(path)) return null;
        return Icons.FromFile(path, string.IsNullOrWhiteSpace(style) ? "raw" : style) ?? Icons.FromFile(path, null);
    }

    /// <summary>Open windows of this app, most recently used first.</summary>
    public List<TrackedWindow> Windows { get; } = [];
    public bool IsRunning => Windows.Count > 0;

    /// <summary>0 = absent .. 1 = fully in the dock (animated when apps appear / disappear).</summary>
    public double Presence { get; set; } = 1;
    public double TargetPresence { get; set; } = 1;

    public Bouncer Bounce { get; } = new();

    /// <summary>The name an app goes by: its Start menu name, else its file description, else <paramref name="fallback"/>.</summary>
    public static string ResolveName(AppIdentity identity, string fallback)
    {
        if (identity.Aumid is { } aumid && ShellItems.DisplayName(ShellItems.AppsFolder + aumid) is { Length: > 0 } shellName)
            return shellName;
        if (identity.ExePath is { } exe && File.Exists(exe))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            }
            catch (Exception)
            {
                // Fall back to the file name.
            }
            return Path.GetFileNameWithoutExtension(exe);
        }
        return fallback;
    }
}

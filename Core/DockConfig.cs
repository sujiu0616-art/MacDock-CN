using System.Text.Json;
using System.Text.Json.Serialization;

namespace MacDock.Core;

internal sealed class DockSettings
{
    public const double DefaultIconSize = 40;
    public const double DefaultMagnifiedSize = 50;
    public const double DefaultMagnificationRatio = DefaultMagnifiedSize / DefaultIconSize;
    public const double MinMagnificationRatio = 1.0;
    public const double MaxMagnificationRatio = 2.0;

    /// <summary>Resting icon size, in device-independent pixels (56 = the Dock of macOS Tahoe).</summary>
    public double IconSize { get; set; } = DefaultIconSize;
    public bool Magnification { get; set; } = true;
    /// <summary>绝对放大尺寸（历史字段）；界面按 <see cref="MagnificationRatio"/> 相对比例编辑。</summary>
    public double MagnifiedSize { get; set; } = DefaultMagnifiedSize;
    public bool AutoHide { get; set; } = false;

    /// <summary>Dock edge: "top" (default) or "bottom".</summary>
    public string Position { get; set; } = "top";

    /// <summary>
    /// 自动隐藏关闭（常驻）时：true = 窗口最大化也保持常驻（现状）；
    /// false = 仅桌面常驻（有应用窗口就收起，不预留工作区）。
    /// </summary>
    public bool ResidentOnMaximized { get; set; } = true;

    /// <summary>仅桌面常驻时，鼠标碰到屏幕边缘是否允许临时呼出 Dock。</summary>
    public bool DesktopEdgeReveal { get; set; } = true;

    /// <summary>Dock 玻璃板离屏幕边缘的距离（DIU，所有常驻/自动隐藏模式通用）；null = 沿用自动 EdgeGap。</summary>
    public double? DesktopEdgeGap { get; set; }

    /// <summary>仅桌面常驻退场方式："slide"=滑动收回（动画期间临时置顶，收完降回普通层）；"instant"=直接隐藏（立刻降回普通层，无滑动）。</summary>
    public string DesktopExitStyle { get; set; } = "slide";

    /// <summary>Start MacDock at sign-in (Run key).</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Background update check when MacDock starts; only reminds when a newer version exists.</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>
    /// 打游戏勿扰模式：别的应用有通知（窗口闪任务栏）时，图标不弹呼吸、Dock 也不为了让人看见呼吸而
    /// 一直留着。游戏全屏时 Dock 摸不到，所以另有全局快捷键 <see cref="GameModeHotkey"/> 切换它。
    /// </summary>
    public bool GameMode { get; set; }

    /// <summary>进游戏（前台是全屏应用）时自动打开勿扰，回到桌面自动解除。</summary>
    public bool GameModeAuto { get; set; } = true;

    /// <summary>
    /// 算作"游戏"的可执行文件（全路径），窗口化时也自动进勿扰：全屏判据只认铺满屏幕的窗口，
    /// 窗口化的游戏拿不到，只能按 exe 认。在游戏图标（含运行中的、启动器拉起的本体）右键菜单里勾选。
    /// </summary>
    public List<string> GameApps { get; set; } = [];

    /// <summary>切换打游戏勿扰模式的全局快捷键，空 = 不绑定。</summary>
    public string GameModeHotkey { get; set; } = "Ctrl+Alt+Shift+G";

    /// <summary>打开启动台的按键（Windows 虚拟键码，例如 0xB3 = 键盘上的"媒体选台"；0 = 不绑定）。</summary>
    public int LaunchpadKey { get; set; } = 115;   // VK_F4

    /// <summary>有 Windows SMTC 媒体会话时，在屏幕顶部显示通用的正在播放灵动岛；不针对任何播放器做深度适配。</summary>
    public bool MusicIsland { get; set; } = true;

    /// <summary>灵动岛位置："auto"=任务栏在顶部时贴程序坞内侧（旧 A1），否则屏幕顶部；"top"=强制屏幕顶部；"bottom"=强制屏幕底部。</summary>
    public string IslandPosition { get; set; } = "auto";

    /// <summary>Interface language: "" follows Windows, otherwise "en" or "it".</summary>
    public string Language { get; set; } = "";

    /// <summary>Appearance: "system" follows Windows, "light" or "dark" forces the theme.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>The monitor the dock lives on (<c>\\.\DISPLAY2</c>); empty = the primary monitor, whichever it is.</summary>
    public string Display { get; set; } = "";

    /// <summary>
    /// As on macOS: pushing the pointer against the dock's edge of another monitor brings the dock there
    /// (until the next start, when it goes back to <see cref="Display"/>).
    /// </summary>
    public bool FollowPointer { get; set; } = true;

    public double MagnificationRatio =>
        IconSize > 0 ? Math.Clamp(MagnifiedSize / IconSize, MinMagnificationRatio, MaxMagnificationRatio) : DefaultMagnificationRatio;

    public void SetMagnificationRatio(double ratio)
    {
        ratio = Math.Clamp(ratio, MinMagnificationRatio, MaxMagnificationRatio);
        MagnifiedSize = Math.Round(IconSize * ratio);
    }

    public static string NormalizePosition(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "bottom" => "bottom",
        _ => "top",
    };

    public static string NormalizeIslandPosition(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "top" => "top",
        "bottom" => "bottom",
        _ => "auto",
    };

    public static string NormalizeDesktopExitStyle(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "instant" => "instant",
        _ => "slide",
    };

    public static string NormalizeTheme(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "dark" => "dark",
        "light" => "light",
        _ => "system",
    };

    public void Clamp()
    {
        Theme = NormalizeTheme(Theme);
        Position = NormalizePosition(Position);
        IslandPosition = NormalizeIslandPosition(IslandPosition);
        DesktopExitStyle = NormalizeDesktopExitStyle(DesktopExitStyle);
        if (DesktopEdgeGap is double gap) DesktopEdgeGap = Math.Clamp(gap, 0, 40);
        IconSize = Math.Clamp(IconSize, 16, 128);
        double ratio = MagnifiedSize > 0 ? MagnifiedSize / IconSize : DefaultMagnificationRatio;
        if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio < MinMagnificationRatio || ratio > MaxMagnificationRatio)
            ratio = DefaultMagnificationRatio;
        MagnifiedSize = Math.Clamp(Math.Round(IconSize * ratio), IconSize, Math.Round(IconSize * MaxMagnificationRatio));
    }
}

/// <summary>
/// 逐应用的设置：图标（样式 / 自定义文件）、登录时启动、以管理员身份运行。
///
/// 这些是**应用自己的属性**，跟在不在 Dock 里无关 —— 启动台里给"画图"设个白底，
/// 不该顺手把它固定进 Dock（用户："不是改变图标之后就必须保留在拓展坞"），
/// 也不该因为没固定就用不了"登录时启动"。
/// 可空的三项表示"没设过"：没设就回落到固定项里的旧字段，再没有就是默认。
/// </summary>
internal sealed class AppOverride
{
    /// <summary>应用的解析名：exe 路径、.lnk 路径或 <c>shell:AppsFolder\&lt;AUMID&gt;</c>。</summary>
    public string Target { get; set; } = "";
    public string? IconStyle { get; set; }
    public string? IconPath { get; set; }
    public bool? OpenAtStart { get; set; }
    public bool? RunAsAdmin { get; set; }

    /// <summary>什么都不设的条目没有意义，写盘前会被清掉。</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(IconStyle) && string.IsNullOrWhiteSpace(IconPath)
        && OpenAtStart is null && RunAsAdmin is null;
}

internal sealed class DockItemConfig
{
    public string Name { get; set; } = "";

    /// <summary>A file, folder or shortcut path, or a shell parsing name such as <c>shell:AppsFolder\&lt;AUMID&gt;</c>.</summary>
    public string Target { get; set; } = "";
    public string? Arguments { get; set; }

    /// <summary>网页应用的网址（非空表示网页应用；Target 同样存网址便于标识）。</summary>
    public string? Url { get; set; }

    /// <summary>旧版字段（登录时启动）。新改动一律写 <see cref="DockConfig.AppOverrides"/>，这里只为兼容已有配置。</summary>
    public bool OpenAtStart { get; set; }

    /// <summary>旧版字段（以管理员身份运行）。同上。</summary>
    public bool RunAsAdmin { get; set; }

    /// <summary>
    /// 自定义图标文件（.png / .ico / .jpg / .exe 内嵌图标）。
    /// 非空时优先于 <see cref="Target"/> 解析出来的图标 —— Windows 上不少程序的图标
    /// 在高 DPI 下是模糊位图，或者根本不是想要的样式，这里让用户直接指定。
    /// </summary>
    public string? IconPath { get; set; }

    /// <summary>
    /// 这个图标的处理方式，**逐项指定**（不再一刀切）：
    ///   null / "auto"  → 所有应用统一白底圆角板（原图标占 70%，四周留出明显白边）
    ///   "white"        → 统一白底，原图标占 70%
    ///   "fill"         → 吸图标自己的边缘色填满画布
    ///   "raw"          → 只裁圆角，什么都不填（保留透明背景）
    ///   "#RRGGBB"      → 用指定颜色填满
    /// </summary>
    public string? IconStyle { get; set; }
}

internal sealed class DockConfig
{
    const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;
    public DockSettings Settings { get; set; } = new();
    public List<DockItemConfig> Items { get; set; } = [];

    /// <summary>
    /// 逐应用的设置（图标样式、自定义图标、登录时启动、以管理员运行），和"在不在 Dock 里"无关。
    ///
    /// 放在这里而不是写进 <see cref="Items"/>：启动台里改一项不该顺手把这个应用固定进 Dock
    /// （用户："不是改变图标之后就必须保留在拓展坞"）。渲染/启动时优先于 <see cref="Items"/> 里的同名字段，
    /// 所以启动台和 Dock 上同一个应用永远一致，菜单里也不用区分"固定没固定"。
    /// </summary>
    public List<AppOverride> AppOverrides { get; set; } = [];

    /// <summary>Folders shown as stacks, between the running apps and the Recycle Bin.</summary>
    public List<DockItemConfig> Folders { get; set; } = [];

    /// <summary>
    /// 用户手动加入启动台的条目（Explorer 右键「添加到启动台」）。启动台默认扫开始菜单；
    /// 这里只存开始菜单扫描结果里没有的额外条目（或之前手动加过的），展示时与扫描结果按应用身份去重合并。
    /// </summary>
    public List<DockItemConfig> LaunchpadItems { get; set; } = [];

    /// <summary>这条应用的设置（没有就是 null）。判据和固定项一致：目标字符串或应用身份相同。</summary>
    public AppOverride? AppOverrideFor(string target) =>
        AppOverrides.LastOrDefault(o => SameTarget(o.Target, target));

    /// <summary>删掉这条应用的设置（在 Dock 里改时用：那边的改动写固定项本身，别被旧设置盖住）。</summary>
    public int RemoveAppOverride(string target) => AppOverrides.RemoveAll(o => SameTarget(o.Target, target));

    static bool SameTarget(string pinned, string target) => AppTargets.Same(pinned, target);

    /// <summary>
    /// 数据目录：默认 <c>%APPDATA%\MacDock</c>，启动器可用 <c>MACDOCK_HOME</c> 覆盖
    /// （本机安装在 <c>D:\MacDock\data</c>，见 <see cref="AppPaths"/>）。
    /// </summary>
    public static string Folder { get; } = AppPaths.Home;

    public static string FilePath => Path.Combine(Folder, "config.json");

    /// <summary>
    /// The data folder of the first versions (called WinDock): its configuration is taken over once, so an
    /// existing dock keeps its apps and settings. Nothing is deleted there.
    /// </summary>
    static void MigrateLegacyFolder()
    {
        try
        {
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinDock", "config.json");
            if (File.Exists(FilePath) || !File.Exists(legacy)) return;
            Directory.CreateDirectory(Folder);
            File.Copy(legacy, FilePath);
            Log.Info("Configuration taken over from the first version's data folder");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Migrating the configuration");
        }
    }

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static DockConfig LoadOrCreate()
    {
        MigrateLegacyFolder();
        try
        {
            if (File.Exists(FilePath))
            {
                // 旧版的任务栏 / 菜单栏字段已删除；System.Text.Json 默认忽略未知成员，旧配置仍可读，
                // 下次保存时这些键自然消失。
                var loaded = JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(FilePath), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Settings ??= new();
                    loaded.Settings.GameApps ??= [];
                    loaded.Items ??= [];
                    loaded.Folders ??= [];
                    loaded.AppOverrides ??= [];
                    loaded.LaunchpadItems ??= [];
                    loaded.Settings.Clamp();
                    if (loaded.Migrate()) loaded.Save();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the configuration");
        }

        var config = new DockConfig { Items = DefaultApps.Discover() };
        config.Save();
        return config;
    }

    /// <summary>Brings a configuration written by an older version up to date; true if it changed.</summary>
    internal bool Migrate()
    {
        bool changed = false;
        // v2: the Start item, first in the dock.
        if (Version < CurrentVersion)
        {
            if (Version < 2 && !Items.Any(i => StartMenu.IsTarget(i.Target))) Items.Insert(0, StartMenu.CreateConfig());
            Version = CurrentVersion;
            changed = true;
        }
        if (MigrateLegacyIconOverrides()) changed = true;
        if (DedupeAppOverrides()) changed = true;
        return changed;
    }

    /// <summary>
    /// 旧版把图标样式/自定义图标写在固定项上；启动台改的是 AppOverrides，两套字段并存时
    /// "跟随默认"回落到固定项旧值、在 Dock 改完清掉 override 又会丢其它应用设置，导致两边图标不一致。
    /// 统一迁到 AppOverrides（已有显式 override 优先），然后清掉固定项上的旧字段。
    /// </summary>
    bool MigrateLegacyIconOverrides()
    {
        bool changed = false;
        foreach (var item in Items.Concat(Folders).Concat(LaunchpadItems))
        {
            bool hasStyle = !string.IsNullOrWhiteSpace(item.IconStyle);
            bool hasPath = !string.IsNullOrWhiteSpace(item.IconPath);
            if (!hasStyle && !hasPath) continue;
            var app = AppOverrideFor(item.Target);
            if (app is null)
            {
                app = new AppOverride { Target = item.Target };
                AppOverrides.Add(app);
            }
            if (hasStyle && string.IsNullOrWhiteSpace(app.IconStyle)) app.IconStyle = item.IconStyle;
            if (hasPath && string.IsNullOrWhiteSpace(app.IconPath)) app.IconPath = item.IconPath;
            item.IconStyle = null;
            item.IconPath = null;
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// 同一个应用可能因为历史别名（exe 与 shell:AppsFolder 条目、MSI .lnk）各存了一条 AppOverride；
    /// 统一合并后只保留最后写入的那条（列表里更靠后 = 更晚追加/修改），保证“最后修改生效”。
    /// </summary>
    bool DedupeAppOverrides()
    {
        if (AppOverrides.Count < 2) return false;
        // 每次 LoadOrCreate 都会跑一遍迁移：先一次性解析身份，再用 SameCore 两两比较。
        // 以前逐对调用 AppTargets.Same，36 条覆盖要重复读几百次快捷方式，光加载配置就 130ms。
        var ids = new List<AppIdentity>(AppOverrides.Count);
        foreach (var item in AppOverrides) ids.Add(AppIdentity.FromTarget(item.Target));
        var kept = new List<int>();
        for (int i = AppOverrides.Count - 1; i >= 0; i--)
        {
            bool duplicate = false;
            foreach (int k in kept)
            {
                if (AppTargets.SameCore(AppOverrides[k].Target, ids[k], AppOverrides[i].Target, ids[i]))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate) kept.Add(i);
        }
        if (kept.Count == AppOverrides.Count) return false;
        kept.Reverse();
        var unique = new List<AppOverride>(kept.Count);
        foreach (int i in kept) unique.Add(AppOverrides[i]);
        AppOverrides.Clear();
        AppOverrides.AddRange(unique);
        return true;
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Saving the configuration");
            return false;
        }
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;

namespace MacDock.Core;

internal enum DockEdge { Bottom, Left, Right, Top }

internal sealed class DockSettings
{
    /// <summary>Resting icon size, in device-independent pixels (56 = the Dock of macOS Tahoe).</summary>
    public double IconSize { get; set; } = 56;
    public bool Magnification { get; set; } = true;
    public double MagnifiedSize { get; set; } = 76;
    public bool AutoHide { get; set; }
    public DockEdge Edge { get; set; } = DockEdge.Bottom;

    /// <summary>
    /// 【已停用】替换 / 隐藏 Windows 原生任务栏。这个项目只是一个单纯的 Dock，不替换任务栏
    /// （2026-12-16 用户明确）；设置窗口、右键菜单和安装包都不再提供入口，Dock 也不再创建
    /// TaskbarReplacer。字段只为兼容旧配置保留，默认 false —— 新配置不会去动别人的任务栏。
    /// </summary>
    public bool ReplaceTaskbar { get; set; } = false;

    /// <summary>
    /// 安全模式：外壳只做"显示 Dock/菜单栏 + 启动应用"，不再介入全局输入、

    /// 不再抢占前台、不再动别的程序的窗口（键盘钩子/StripGuard/前台 hack 全部关闭）。
    /// 代价：F4 打开启动台失效、火狐那个 Battery Watcher 小窗会重新透出来。
    /// </summary>
    public bool SafeMode { get; set; }

    /// <summary>【已停用】"临时显示 / 隐藏任务栏"的快捷键：不再注册，字段只为兼容旧配置保留。</summary>
    public string TaskbarHotkey { get; set; } = "Ctrl+Alt+Shift+B";

    /// <summary>Start MacDock at sign-in (Run key). On by default: the dock replaces the taskbar.</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Win+1 … Win+9 start / activate the dock's apps (taken away from Explorer while the dock runs).</summary>
    public bool NumberShortcuts { get; set; } = true;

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

    /// <summary>切换打游戏勿扰模式的全局快捷键，空 = 不绑定（与任务栏快捷键同一套写法）。</summary>
    public string GameModeHotkey { get; set; } = "Ctrl+Alt+Shift+G";

    /// <summary>打开启动台的按键（Windows 虚拟键码，例如 0xB3 = 键盘上的"媒体选台"；0 = 不绑定）。</summary>
    public int LaunchpadKey { get; set; }

    /// <summary>
    /// 【已停用】macOS 风格菜单栏在 2026-11-04 下线（托盘交还 Windows 原生任务栏，见 HANDOVER §0）。
    /// 字段只保留给旧配置文件解析用，没有任何代码读它。
    /// </summary>
    public bool MenuBar { get; set; } = true;

    /// <summary>Interface language: "" follows Windows, otherwise "en" or "it".</summary>
    public string Language { get; set; } = "";

    /// <summary>旧版的"精灵"缩窗动画已删除：字段保留只为兼容老配置文件的解析。</summary>
    public bool Genie { get; set; }

    /// <summary>【已停用】见 <see cref="MenuBar"/>：菜单栏下线后不再有多显示器菜单栏。</summary>
    public bool MenuBarOnAllDisplays { get; set; } = true;

    /// <summary>The monitor the dock lives on (<c>\\.\DISPLAY2</c>); empty = the primary monitor, whichever it is.</summary>
    public string Display { get; set; } = "";

    /// <summary>
    /// 托盘图标的显示顺序（菜单栏上拖动排序的结果）。键优先用图标的 GUID（<c>guid:xxx</c>），
    /// 没有 GUID 的老式图标退回应用名（<c>title:应用名</c>）。新增字段：老配置读进来是空表，
    /// 就按系统给的顺序显示。
    /// </summary>
    public List<string> TrayOrder { get; set; } = [];

    /// <summary>
    /// As on macOS: pushing the pointer against the dock's edge of another monitor brings the dock there
    /// (until the next start, when it goes back to <see cref="Display"/>).
    /// </summary>
    public bool FollowPointer { get; set; } = true;

    public void Clamp()
    {
        IconSize = Math.Clamp(IconSize, 16, 128);
        MagnifiedSize = Math.Clamp(MagnifiedSize, IconSize, 256);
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
    ///   null / "auto"  → 按默认规则（6 个异形图标套白底，其余吸边缘色填满）
    ///   "white"        → 统一白底，原图标占 85%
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
    public List<DockItemConfig> Folders { get; set; } = [new DockItemConfig { Target = KnownFolders.Downloads }];

    /// <summary>这条应用的设置（没有就是 null）。判据和固定项一致：目标字符串或应用身份相同。</summary>
    public AppOverride? AppOverrideFor(string target) =>
        AppOverrides.FirstOrDefault(o => SameTarget(o.Target, target));

    /// <summary>删掉这条应用的设置（在 Dock 里改时用：那边的改动写固定项本身，别被旧设置盖住）。</summary>
    public int RemoveAppOverride(string target) => AppOverrides.RemoveAll(o => SameTarget(o.Target, target));

    static bool SameTarget(string pinned, string target) =>
        string.Equals(pinned, target, StringComparison.OrdinalIgnoreCase)
        || AppIdentity.FromTarget(pinned).Matches(AppIdentity.FromTarget(target));

    /// <summary>当前生效的安全模式（由 Dock 启动时写入，WindowActions 等无实例的地方读它）。</summary>
    public static bool SafeMode { get; set; }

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
                var loaded = JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(FilePath), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Settings ??= new();
                    loaded.Settings.TrayOrder ??= [];
                    loaded.Settings.GameApps ??= [];
                    loaded.Items ??= [];
                    loaded.Folders ??= [];
                    loaded.AppOverrides ??= [];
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
    bool Migrate()
    {
        if (Version >= CurrentVersion) return false;
        // v2: the Start item, first in the dock.
        if (Version < 2 && !Items.Any(i => StartMenu.IsTarget(i.Target))) Items.Insert(0, StartMenu.CreateConfig());
        Version = CurrentVersion;
        return true;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Saving the configuration");
        }
    }
}

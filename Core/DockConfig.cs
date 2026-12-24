using System.Security.Cryptography;
using System.Text;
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

    /// <summary>Resting icon size, in device-independent pixels.</summary>
    public double IconSize { get; set; } = DefaultIconSize;
    public bool Magnification { get; set; } = true;
    /// <summary>绝对放大尺寸（历史字段）；界面按 <see cref="MagnificationRatio"/> 相对比例编辑。</summary>
    public double MagnifiedSize { get; set; } = DefaultMagnifiedSize;
    public bool AutoHide { get; set; } = false;

    /// <summary>Dock edge: "top" (default) or "bottom".</summary>
    public string Position { get; set; } = "top";

    /// <summary>
    /// 自动隐藏关闭（常驻）时：true = 窗口最大化也保持常驻（现状）；
    /// false = 仅桌面常驻（有最大化窗口时收起，普通窗口上方直接覆盖）。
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

    /// <summary>Interface language: "" follows Windows, otherwise "zh-CN", "en" or "it".</summary>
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
        GameApps ??= [];
        GameApps = GameApps.Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
    }

    /// <summary>
    /// 原位复制设置值（不改 <see cref="DockSettings"/> 实例本身的引用）。
    /// 设置窗口一直持有同一个 Settings 引用：ReloadPinned 若把 _config 整体换掉，
    /// 设置窗口再改就会写进已经脱钩的旧对象。
    /// </summary>
    public void CopyFrom(DockSettings other)
    {
        IconSize = other.IconSize;
        Magnification = other.Magnification;
        MagnifiedSize = other.MagnifiedSize;
        AutoHide = other.AutoHide;
        Position = other.Position;
        ResidentOnMaximized = other.ResidentOnMaximized;
        DesktopEdgeReveal = other.DesktopEdgeReveal;
        DesktopEdgeGap = other.DesktopEdgeGap;
        DesktopExitStyle = other.DesktopExitStyle;
        StartWithWindows = other.StartWithWindows;
        AutoCheckUpdates = other.AutoCheckUpdates;
        GameMode = other.GameMode;
        GameModeAuto = other.GameModeAuto;
        GameApps = new List<string>(other.GameApps ?? []);
        GameModeHotkey = other.GameModeHotkey;
        LaunchpadKey = other.LaunchpadKey;
        MusicIsland = other.MusicIsland;
        IslandPosition = other.IslandPosition;
        Language = other.Language;
        Theme = other.Theme;
        Display = other.Display;
        FollowPointer = other.FollowPointer;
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
    const int MaxCorruptBackups = 5;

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
    /// 测试专用数据目录覆盖。默认是 <see cref="AppPaths.Home"/>（<c>%APPDATA%\MacDock</c> 或 <c>MACDOCK_HOME</c>）。
    /// 正式代码不要写这个字段；测试只在 <c>[Collection("ConfigIo")]</c> 内设置并在 Dispose 还原。
    /// </summary>
    internal static string? HomeOverrideForTests;

    /// <summary>数据目录：默认 <c>%APPDATA%\MacDock</c>，可用环境变量 <c>MACDOCK_HOME</c> 覆盖。</summary>
    public static string Folder => HomeOverrideForTests ?? AppPaths.Home;

    public static string FilePath => Path.Combine(Folder, "config.json");

    /// <summary>
    /// 当原配置文件因被独占锁定、权限不足等 IO 原因读不出来时为 true：
    /// 内存里允许先用默认骨架让 UI 起来，但 <see cref="Save"/> 必须拒绝覆盖原文件。
    /// </summary>
    internal bool IsDegradedUnsaved;

    /// <summary>用另一份配置的值原位更新本对象（保持本对象和 Settings 的实例引用都不变）。</summary>
    internal void CopyFrom(DockConfig other)
    {
        Version = other.Version;
        Settings.CopyFrom(other.Settings);
        Items = new List<DockItemConfig>(other.Items);
        Folders = new List<DockItemConfig>(other.Folders);
        AppOverrides = new List<AppOverride>(other.AppOverrides);
        LaunchpadItems = new List<DockItemConfig>(other.LaunchpadItems);
    }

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
        Mutex? gate = AcquireConfigLockQuietly(TimeSpan.FromSeconds(5));
        try
        {
            // 没拿到锁（极端情况下别的进程卡在写盘）也只读一次当前磁盘内容，绝不盲写默认配置。
            var config = LoadOrCreateCore(out bool needsSave);
            if (gate is not null && !config.IsDegradedUnsaved && needsSave) SaveCore(config);
            return config;
        }
        finally { ReleaseConfigLock(gate); }
    }

    /// <summary>
    /// 跨进程、跨线程统一的“锁内读最新 → 改切片 → 原子写回”入口。
    /// <paramref name="mutate"/> 返回 true 表示需要写盘；返回 false 表示无需修改（若加载时跑了迁移仍会自动保存迁移结果）。
    /// 返回 true 表示已落盘（或无需写盘）；返回 false 表示锁超时、原文件被占用/无权限读取或写盘失败，原文件保持不动。
    /// </summary>
    internal static bool TryUpdate(Func<DockConfig, bool> mutate, TimeSpan? timeout = null)
    {
        Mutex? gate = AcquireConfigLockQuietly(timeout ?? TimeSpan.FromSeconds(5));
        if (gate is null)
        {
            Log.Info("Configuration update skipped: lock timeout");
            return false;
        }
        try
        {
            var config = LoadOrCreateCore(out bool needsSave);
            if (config.IsDegradedUnsaved) return false; // 原文件读取失败：绝不拿内存默认配置去覆盖它
            bool changed;
            try { changed = mutate(config); }
            catch (Exception ex)
            {
                Log.Error(ex, "Applying a configuration change");
                return false;
            }
            if (!changed && !needsSave) return true;
            return SaveCore(config);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Updating the configuration");
            return false;
        }
        finally { ReleaseConfigLock(gate); }
    }

    /// <summary>锁内读取与归一化，不写盘；保存决策交给外层（LoadOrCreate 或 TryUpdate）。</summary>
    static DockConfig LoadOrCreateCore(out bool needsSave)
    {
        needsSave = false;
        MigrateLegacyFolder();

        // 不要用 File.Exists 预判“文件是否存在”：被独占锁住时它可能返回 false，导致误判成首次运行。
        // 直接以 FileMode.Open 的结果区分 FileNotFound（真不存在）与其他 IO/权限错误（文件存在但当前读不了）。
        Exception? lastIoError = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                byte[] raw;
                using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    raw = ms.ToArray();
                }
                var loaded = JsonSerializer.Deserialize<DockConfig>(raw, JsonOptions);
                if (loaded is null) return RecoverCorruptConfiguration(new JsonException("Configuration root is null"), out needsSave);

                loaded.Settings ??= new();
                loaded.Settings.GameApps ??= [];
                loaded.Items = CleanItems(loaded.Items);
                loaded.Folders = CleanItems(loaded.Folders);
                loaded.LaunchpadItems = CleanItems(loaded.LaunchpadItems);
                loaded.AppOverrides = CleanOverrides(loaded.AppOverrides);
                loaded.Settings.Clamp();
                needsSave = loaded.Migrate();
                return loaded;
            }
            catch (FileNotFoundException)
            {
                // 首次运行：没有原文件，直接生成默认配置并交给外层保存。
                var fresh = CreateDefaultConfig();
                needsSave = true;
                return fresh;
            }
            catch (DirectoryNotFoundException)
            {
                var fresh = CreateDefaultConfig();
                needsSave = true;
                return fresh;
            }
            catch (JsonException ex)
            {
                return RecoverCorruptConfiguration(ex, out needsSave);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                lastIoError = ex;
                if (attempt < 3) Thread.Sleep(30 * (attempt + 1));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Reading the configuration (unexpected error, file left untouched)");
                return CreateUnreadableDefault();
            }
        }

        Log.Error(lastIoError ?? new IOException("Unknown configuration read error"), "Reading the configuration (file left untouched)");
        return CreateUnreadableDefault();
    }

    static List<DockItemConfig> CleanItems(List<DockItemConfig>? items) =>
        items is null ? [] : items.Where(i => i is not null).ToList();

    static List<AppOverride> CleanOverrides(List<AppOverride>? items) =>
        items is null ? [] : items.Where(i => i is not null).ToList();

    static DockConfig CreateDefaultConfig() => new() { Items = DefaultApps.Discover() };

    static DockConfig CreateUnreadableDefault()
    {
        var config = CreateDefaultConfig();
        config.IsDegradedUnsaved = true;
        return config;
    }

    static DockConfig RecoverCorruptConfiguration(Exception cause, out bool needsSave)
    {
        Log.Error(cause, "Configuration JSON is corrupt");
        needsSave = false;
        try
        {
            Directory.CreateDirectory(Folder);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string backup = Path.Combine(Folder, $"config.corrupt-{stamp}.json");
            int seq = 1;
            while (File.Exists(backup)) backup = Path.Combine(Folder, $"config.corrupt-{stamp}-{seq++}.json");
            File.Copy(FilePath, backup, overwrite: false);
            if (!File.Exists(backup) || new FileInfo(backup).Length != new FileInfo(FilePath).Length)
                throw new IOException("Corrupt configuration backup could not be verified.");

            // 只保留最近 5 份损坏备份，避免长期积累占满磁盘。
            foreach (string old in Directory.GetFiles(Folder, "config.corrupt-*.json")
                         .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                         .Skip(MaxCorruptBackups))
            {
                try { File.Delete(old); } catch (Exception ex) { Log.Info($"Old corrupt backup cleanup failed: {ex.Message}"); }
            }

            Log.Info($"Corrupt configuration backed up to {backup}");
            var fresh = CreateDefaultConfig();
            needsSave = true;
            return fresh;
        }
        catch (Exception ex)
        {
            // 备份都写不进去（磁盘满/无权限）时，绝不能拿默认配置去覆盖原文件。
            Log.Error(ex, "Backing up corrupt configuration failed; original left untouched");
            return CreateUnreadableDefault();
        }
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

    bool DedupeAppOverrides()
    {
        if (AppOverrides.Count < 2) return false;
        // 每次 LoadOrCreate 都会跑一遍迁移：先一次性解析身份，再用 SameCore 两两比较，
        // 避免逐对调用 AppTargets.Same 反复解析快捷方式。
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
        if (IsDegradedUnsaved)
        {
            Log.Info("Configuration save refused: original file was not readable and remains untouched");
            return false;
        }
        Mutex? gate = AcquireConfigLockQuietly(TimeSpan.FromSeconds(5));
        if (gate is null) return false;
        try { return SaveCore(this); }
        finally { ReleaseConfigLock(gate); }
    }

    /// <summary>唯一临时文件 + 落盘刷新 + 原子替换；只在持有配置锁或单线程初始化时调用。</summary>
    static bool SaveCore(DockConfig config)
    {
        string tmp = "";
        bool moved = false;
        try
        {
            Directory.CreateDirectory(Folder);
            tmp = Path.Combine(Folder, $"config.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(config, JsonOptions);
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tmp, FilePath, overwrite: true);
                    moved = true;
                    return true;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 3)
                {
                    Thread.Sleep(20 * (attempt + 1));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Saving the configuration");
            return false;
        }
        finally
        {
            if (!moved && tmp.Length > 0)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (Exception ex) { Log.Info($"Temporary config cleanup failed: {ex.Message}"); }
            }
        }
    }

    /// <summary>
    /// 锁名带规范化数据目录的 SHA-256 前缀：不同 MACDOCK_HOME 互不阻塞；
    /// 同一数据目录的 Dock、--launchpad、--add-to-dock、--set-autostart 共享同一把锁。
    /// 不能用 string.GetHashCode()（.NET 每进程随机种子，跨进程不一致）。
    /// </summary>
    static string ConfigMutexName()
    {
        string normalized = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return @"Local\MacDock.ConfigLock." + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    static Mutex? AcquireConfigLockQuietly(TimeSpan timeout)
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, ConfigMutexName());
            bool owned;
            try { owned = mutex.WaitOne(timeout); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned)
            {
                mutex.Dispose();
                return null;
            }
            CleanupStaleTempFiles();
            return mutex;
        }
        catch (Exception ex)
        {
            mutex?.Dispose();
            Log.Error(ex, "Acquiring the configuration lock");
            return null;
        }
    }

    static void ReleaseConfigLock(Mutex? mutex)
    {
        if (mutex is null) return;
        try { mutex.ReleaseMutex(); }
        catch (Exception ex) { Log.Error(ex, "Releasing the configuration lock"); }
        finally { mutex.Dispose(); }
    }

    static void CleanupStaleTempFiles()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string file in Directory.GetFiles(Folder, "config.*.tmp"))
            {
                try { if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file); }
                catch { /* best effort */ }
            }
        }
        catch { /* folder may not exist yet */ }
    }
}

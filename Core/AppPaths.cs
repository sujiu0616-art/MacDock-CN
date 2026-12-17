using System.IO;

namespace MacDock.Core;

/// <summary>
/// 配置 / 日志 / 缓存所在的数据目录。
///
/// 默认是 <c>%APPDATA%\MacDock</c>（Windows 的惯例位置）。启动器可以用环境变量
/// <c>MACDOCK_HOME</c> 把它指到别处 —— 本机安装就是这么做的：程序装在 <c>D:\MacDock\app</c>、
/// 运行时在 <c>D:\MacDock\runtime</c>、数据在 <c>D:\MacDock\data</c>，整个 app 不往 C 盘写东西
/// （2026-11-28 用户要求"不要散落在 C 盘"）。
///
/// 只认环境变量、不认注册表里跑的当前目录：启动器（<c>MacDock.vbs</c>）设好后传下来，
/// 命令行走同一个进程树，所以 <c>--add-to-dock</c>、<c>--quit</c> 这些也会落到同一份配置上。
/// </summary>
internal static class AppPaths
{
    /// <summary>启动器用来覆盖数据目录的环境变量名。</summary>
    public const string HomeVariable = "MACDOCK_HOME";

    /// <summary>数据目录（绝对路径，末尾没有反斜杠）。</summary>
    public static string Home { get; } = Resolve();

    static string Resolve()
    {
        string? overridden = Environment.GetEnvironmentVariable(HomeVariable)?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(overridden)) return overridden.EndsWith('\\') ? overridden[..^1] : overridden;
        // Installed copies launched from an Explorer whose environment pre-dates the machine-level
        // MACDOCK_HOME variable must still use the sibling data directory. Otherwise a fresh install
        // gets split between {app}\data and %APPDATA%\MacDock until Explorer is restarted.
        string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string installedData = Path.Combine(baseDir, "data");
        if (File.Exists(Path.Combine(baseDir, "unins000.exe")) && Directory.Exists(installedData)) return installedData;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MacDock");
    }
}

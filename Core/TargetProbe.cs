namespace MacDock.Core;

/// <summary>
/// 判断一条固定项 / 启动台条目的目标现在还存不存在（软件卸载、快捷方式残留、打包应用卸载）。
/// Dock 图标和启动台手动条目共用这一份判据，避免卸载后留下打不开的幽灵图标。
/// </summary>
internal static class TargetProbe
{
    public static bool Exists(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        var text = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (text.Length == 0) return false;
        // 打包应用（shell:AppsFolder\AUMID）和虚拟项必须真的问一下 shell：应用卸载后路径前缀还在，
        // 只看字符串会留下一个打不开的幽灵图标。
        if (text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("::", StringComparison.Ordinal))
            return ShellItems.Exists(text);
        if (File.Exists(text)) return LnkTargetExists(text);
        return Directory.Exists(text);
    }

    static bool LnkTargetExists(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return true;
        // 快捷方式文件本身还在、但目标程序已卸载（桌面/开始菜单残留 .lnk）时也不能再显示；
        // 能解出 exe 就验证 exe 还在，能解出 AUMID 就验证打包应用还装着。解不出目标时保持显示。
        var identity = AppIdentity.FromTarget(path);
        if (!string.IsNullOrWhiteSpace(identity.ExePath))
            return File.Exists(identity.ExePath) || Directory.Exists(identity.ExePath);
        if (!string.IsNullOrWhiteSpace(identity.Aumid))
            return ShellItems.Exists(ShellItems.AppsFolder + identity.Aumid);
        return true;
    }
}

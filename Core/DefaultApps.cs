namespace MacDock.Core;

/// <summary>
/// Builds the first-run dock from the Windows / Microsoft system apps in the bundled icon library.
/// 顺序就是 <see cref="IconLibrary.Entries"/> 的顺序；本机没装的那条会跳过（FromAumid 拿不到显示名）。
/// </summary>
internal static class DefaultApps
{
    public static List<DockItemConfig> Discover()
    {
        var result = new List<DockItemConfig> { StartMenu.CreateConfig() };
        foreach (var entry in IconLibrary.Entries)
        {
            var item = FromAumid(entry.Aumid, entry.Style);
            if (item is not null) result.Add(item);
        }

        if (result.Count == 1)
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            result.Add(new DockItemConfig { Name = Loc.T("File Explorer"), Target = explorer, IconStyle = "white" });
        }
        return result;
    }

    static DockItemConfig? FromAumid(string? aumid, string style)
    {
        if (aumid is null) return null;
        var target = ShellItems.AppsFolder + aumid;
        var name = ShellItems.DisplayName(target);
        return string.IsNullOrWhiteSpace(name) ? null : new DockItemConfig { Name = name, Target = target, IconStyle = style };
    }
}

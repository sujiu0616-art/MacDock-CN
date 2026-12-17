namespace MacDock.Core;

/// <summary>Builds the first-run dock from the apps actually installed on this PC.</summary>
internal static class DefaultApps
{
    // Store / packaged apps by AUMID, desktop apps by Start-menu shortcut name. Style is written into
    // every fresh config explicitly. All default apps use the unified white squircle so their
    // visible tile height and outer contour stay consistent across mixed icon sources.
    static readonly (string? Aumid, string? Shortcut, string Style)[] Candidates =
    [
        ("Microsoft.Windows.Explorer", null, "white"),
        ("Microsoft.WindowsStore_8wekyb3d8bbwe!App", null, "white"),
        ("Microsoft.Windows.Photos_8wekyb3d8bbwe!App", null, "white"),
        (null, "Spotify", "white"),
        ("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", null, "white"),
        ("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", null, "white"),
        ("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, "white"),
        ("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", null, "white"),
    ];

    public static List<DockItemConfig> Discover()
    {
        var result = new List<DockItemConfig> { StartMenu.CreateConfig() };
        foreach (var (aumid, shortcut, style) in Candidates)
        {
            var item = FromAumid(aumid, style) ?? FromShortcut(shortcut, style);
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

    static DockItemConfig? FromShortcut(string? name, string style)
    {
        if (name is null) return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                     Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                 })
        {
            if (!Directory.Exists(root)) continue;
            var lnk = Directory.EnumerateFiles(root, name + ".lnk", options).FirstOrDefault();
            if (lnk is not null) return new DockItemConfig { Name = name, Target = lnk, IconStyle = style };
        }
        return null;
    }
}

using MacDock.Core;

namespace MacDock.Tests;

public class IconLibraryTests
{
    [Fact]
    public void Library_covers_the_25_system_apps_with_light_and_dark_resources()
    {
        Assert.Equal(25, IconLibrary.Entries.Count);
        Assert.Equal(25, IconLibrary.Entries.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(25, IconLibrary.Entries.Select(e => e.Aumid).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var entry in IconLibrary.Entries)
        {
            Assert.NotNull(IconLibrary.For(entry.Target, null, null, dark: false));
            Assert.NotNull(IconLibrary.For(entry.Target, null, null, dark: true));
            Assert.NotNull(IconLibrary.For(entry.Target, null, entry.Style, dark: false));
        }
    }

    [Fact]
    public void Explicit_style_override_that_differs_from_the_baked_style_skips_the_library()
    {
        const string paint = "shell:AppsFolder\\Microsoft.Paint_8wekyb3d8bbwe!App";
        const string xbox = "shell:AppsFolder\\Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App";

        // 默认 / auto / 同款样式用库；改成别的样式交给 IconArt 现算。
        Assert.NotNull(IconLibrary.For(paint, null, null, dark: false));
        Assert.NotNull(IconLibrary.For(paint, null, "auto", dark: false));
        Assert.NotNull(IconLibrary.For(paint, null, "white", dark: false));
        Assert.Null(IconLibrary.For(paint, null, "fill", dark: false));
        Assert.Null(IconLibrary.For(paint, null, "dark", dark: false));

        Assert.NotNull(IconLibrary.For(xbox, null, null, dark: false));
        Assert.NotNull(IconLibrary.For(xbox, null, "dark", dark: false));
        Assert.Null(IconLibrary.For(xbox, null, "white", dark: false));
        Assert.Null(IconLibrary.For(xbox, null, "fill", dark: false));
    }

    [Fact]
    public void Edge_matches_by_aumid_exe_and_shortcut_name()
    {
        var byAumid = IconLibrary.Find("shell:AppsFolder\\MSEdge", null);
        var byExe = IconLibrary.Find(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", null);
        var byLnk = IconLibrary.Find(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk", null);

        Assert.NotNull(byAumid);
        Assert.Equal("edge", byAumid.Key);
        Assert.Same(byAumid, byExe);
        Assert.Same(byAumid, byLnk);
    }
}

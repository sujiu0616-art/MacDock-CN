using System.IO;
using MacDock.Core;

namespace MacDock.Tests;

/// <summary>
/// 应用级设置（<see cref="DockConfig.AppOverrides"/>）：图标、登录时启动、以管理员运行。
/// 与"在不在 Dock 里"无关；有值时优先于固定项里的旧字段。
/// </summary>
public class AppOverrideTests
{
    static string Exe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");

    [Fact]
    public void App_settings_beat_the_legacy_pinned_fields()
    {
        var pinned = new DockItemConfig { Target = Exe, RunAsAdmin = false, OpenAtStart = false };
        var app = new AppOverride { Target = Exe, RunAsAdmin = true, OpenAtStart = true };

        var item = new DockItem(pinned, app);

        Assert.True(item.RunAsAdmin);
        Assert.True(item.OpenAtStart);
    }

    [Fact]
    public void The_legacy_pinned_fields_still_work_on_their_own()
    {
        var item = new DockItem(new DockItemConfig { Target = Exe, RunAsAdmin = true, OpenAtStart = true });

        Assert.True(item.RunAsAdmin);
        Assert.True(item.OpenAtStart);
    }

    [Fact]
    public void App_settings_are_per_app_and_removable()
    {
        var config = new DockConfig();
        config.AppOverrides.Add(new AppOverride { Target = Exe, RunAsAdmin = true });

        Assert.True(config.AppOverrideFor(Exe.ToUpperInvariant())!.RunAsAdmin);   // 路径比较忽略大小写
        Assert.Null(config.AppOverrideFor(@"C:\no-such-app\other.exe"));

        Assert.Equal(1, config.RemoveAppOverride(Exe));
        Assert.Equal(0, config.RemoveAppOverride(Exe));                           // 再删一次什么都不做
    }

    [Fact]
    public void An_override_that_sets_nothing_is_empty()
    {
        Assert.True(new AppOverride { Target = Exe }.IsEmpty);
        Assert.False(new AppOverride { Target = Exe, RunAsAdmin = false }.IsEmpty);   // false 也是"设过了"
        Assert.False(new AppOverride { Target = Exe, OpenAtStart = true }.IsEmpty);
        Assert.False(new AppOverride { Target = Exe, IconStyle = "white" }.IsEmpty);
        Assert.False(new AppOverride { Target = Exe, IconPath = @"C:\x.png" }.IsEmpty);
    }

    [Fact]
    public void The_last_duplicate_override_wins_and_migration_collapses_it()
    {
        var config = new DockConfig();
        config.AppOverrides.Add(new AppOverride { Target = Exe, IconStyle = "white" });
        config.AppOverrides.Add(new AppOverride { Target = Exe.ToUpperInvariant(), IconStyle = "fill" });

        Assert.Equal("fill", config.AppOverrideFor(Exe)!.IconStyle);

        Assert.True(config.Migrate());
        Assert.Single(config.AppOverrides);
        Assert.Equal("fill", config.AppOverrides[0].IconStyle);
        Assert.False(config.Migrate());
    }

    [Fact]
    public void Display_names_used_for_shell_exe_aliases_are_normalized()
    {
        Assert.Equal("filmcraft", AppTargets.NormalizeName("FilmCraft"));
        Assert.Equal("filmcraft", AppTargets.NormalizeName("film-craft"));
        Assert.Null(AppTargets.NormalizeName("ab"));
        Assert.True(AppTargets.NamesIntersect(["filmcraft"], ["FilmCraft"]));
        Assert.False(AppTargets.NamesIntersect(["filmcraft"], ["photocraft"]));
        Assert.True(AppTargets.Same(@"C:\apps\A.exe", @"c:\APPS\a.EXE"));
        Assert.False(AppTargets.Same("", @"C:\apps\a.exe"));
    }

    [Fact]
    public void App_settings_do_not_pin_the_app()
    {
        var config = new DockConfig();
        config.AppOverrides.Add(new AppOverride { Target = Exe, OpenAtStart = true, RunAsAdmin = true });

        Assert.Empty(config.Items);
        Assert.NotNull(config.AppOverrideFor(Exe));
    }
}

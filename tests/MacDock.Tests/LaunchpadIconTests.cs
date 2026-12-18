using System.IO;
using System.Windows.Media;
using MacDock.Core;

namespace MacDock.Tests;

/// <summary>
/// 启动台的图标：启动台里设的覆盖优先于固定项自己的设置，两者都没有就走默认规则。
/// 覆盖（<see cref="Dockconfig.AppOverrides"/>）和"在不在 Dock 里"是两件事 ——
/// 改图标不会把应用固定进 Dock。
/// </summary>
public class LaunchpadIconTests
{
    static string Exe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");

    static System.Windows.Media.Imaging.BitmapSource Load(LaunchpadEntry entry, DockItemConfig? pinned = null, AppOverride? icon = null)
    {
        var config = new DockConfig();
        if (pinned is not null) config.Items.Add(pinned);
        if (icon is not null) config.AppOverrides.Add(icon);
        return Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(LaunchpadModel.AdjustIcon(entry, config));
    }

    static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource icon)
    {
        // 现渲染出来的是 Pbgra32（预乘），从磁盘缓存读回来的是 Bgra32（直通）。
        // 直接 CopyPixels 会拿"预乘字节"去比"直通字节"，永远不等 —— 先统一成非预乘。
        var flat = icon.Format == PixelFormats.Bgra32
            ? icon
            : new System.Windows.Media.Imaging.FormatConvertedBitmap(icon, PixelFormats.Bgra32, null, 0);
        var stride = flat.PixelWidth * 4;
        var bytes = new byte[stride * flat.PixelHeight];
        flat.CopyPixels(bytes, stride, 0);
        return bytes;
    }

    /// <summary>
    /// 两张图看起来是否一样。全透明像素的 RGB 是垃圾值（预乘 alpha 下无意义）：
    /// 现渲染出来的那张和从磁盘缓存读回来的那张在这些位置上会不同，但人眼看到的一样。
    /// 预乘 ↔ 直通 转一趟还有 ±1 的舍入，逐通道给 1 的容差。
    /// </summary>
    static bool SameVisiblePixels(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i += 4)
        {
            if (a[i + 3] == 0 && b[i + 3] == 0) continue;
            if (Math.Abs(a[i] - b[i]) > 1) return false;
            if (Math.Abs(a[i + 1] - b[i + 1]) > 1) return false;
            if (Math.Abs(a[i + 2] - b[i + 2]) > 1) return false;
            if (Math.Abs(a[i + 3] - b[i + 3]) > 1) return false;
        }
        return true;
    }

    [Fact]
    public void Without_any_setting_the_default_rule_applies()
    {
        var icon = Load(new LaunchpadEntry("Notepad", Exe));

        Assert.Equal(128, icon.PixelWidth);
        Assert.Equal(128, icon.PixelHeight);
    }

    [Theory]
    [InlineData("white")]
    [InlineData("dark")]
    [InlineData("fill")]
    [InlineData("raw")]
    public void The_pinned_style_is_honoured(string style)
    {
        var icon = Load(new LaunchpadEntry("Notepad", Exe), new DockItemConfig { Target = Exe, IconStyle = style });
        var expected = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(
            IconArt.Squircle(ShellItems.Icon(Exe), 128, Exe, style));

        Assert.True(SameVisiblePixels(Pixels(expected), Pixels(icon)), $"{style} 渲染结果和 Dock 那条不一致");
    }

    [Fact]
    public void A_launchpad_override_beats_the_pinned_style()
    {
        var pinned = new DockItemConfig { Target = Exe, IconStyle = "white" };
        var overridden = Load(new LaunchpadEntry("Notepad", Exe), pinned, new AppOverride { Target = Exe, IconStyle = "raw" });
        var raw = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(
            IconArt.Squircle(ShellItems.Icon(Exe), 128, Exe, "raw"));
        var white = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(
            IconArt.Squircle(ShellItems.Icon(Exe), 128, Exe, "white"));

        Assert.True(SameVisiblePixels(Pixels(raw), Pixels(overridden)), "override 的 raw 没有盖住固定项的 white");
        Assert.False(SameVisiblePixels(Pixels(white), Pixels(overridden)), "white 与 raw 居然画出了同一张图");
    }

    [Fact]
    public void A_custom_icon_file_wins_over_the_style()
    {
        var file = Path.Combine(Path.GetTempPath(), "macdock-icon-test.png");
        SaveTinyPng(file);
        try
        {
            var icon = Load(new LaunchpadEntry("Notepad", Exe),
                new DockItemConfig { Target = Exe, IconStyle = "white" },
                new AppOverride { Target = Exe, IconPath = file, IconStyle = "white" });

            // 自定义图标走 Icons.FromFile 的缓存：命中同一个对象就说明确实是那个文件渲染出来的
            Assert.Same(Icons.FromFile(file, "white"), icon);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Overrides_are_per_app_and_removable()
    {
        var config = new DockConfig();
        config.AppOverrides.Add(new AppOverride { Target = Exe, IconStyle = "white" });

        Assert.NotNull(config.AppOverrideFor(Exe.ToUpperInvariant()));   // 路径比较忽略大小写
        Assert.Null(config.AppOverrideFor(@"C:\no-such-app\other.exe"));

        Assert.Equal(1, config.RemoveAppOverride(Exe));
        Assert.Null(config.AppOverrideFor(Exe));
        Assert.Equal(0, config.RemoveAppOverride(Exe));                  // 再删一次什么都不做
    }

    [Fact]
    public void An_override_does_not_pin_the_app()
    {
        // 纯内存检查：写图标覆盖不碰 Items（Dock 里不该因此多一条）
        var config = new DockConfig();
        config.AppOverrides.Add(new AppOverride { Target = Exe, IconStyle = "white" });

        Assert.Empty(config.Items);
        Assert.NotNull(config.AppOverrideFor(Exe));
    }

    [Fact]
    public void A_packaged_app_uses_its_own_parsing_name_as_the_hint()
    {
        var aumid = "OpenAI.Codex_2p2nqsd0c76g0!App";
        var entry = new LaunchpadEntry("ChatGPT", ShellItems.AppsFolder + aumid);

        LaunchpadModel.AdjustIcon(entry, new DockConfig());

        // 打包应用的 Shortcut 本身就是目标，不该被当成 .lnk 去解（解不出来会把 Target 弄空）
        Assert.Equal(ShellItems.AppsFolder + aumid, entry.Target);
    }

    /// <summary>4×4 的不透明红色 PNG —— 只要求能被 WPF 解码。</summary>
    static void SaveTinyPng(string path)
    {
        var pixels = new byte[4 * 4 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xE0; pixels[i + 1] = 0x30; pixels[i + 2] = 0x30; pixels[i + 3] = 0xFF;
        }
        var source = System.Windows.Media.Imaging.BitmapSource.Create(4, 4, 96, 96, PixelFormats.Pbgra32, null, pixels, 4 * 4);
        source.Freeze();
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}

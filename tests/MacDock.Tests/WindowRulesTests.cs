using MacDock.Core;

namespace MacDock.Tests;

/// <summary>
/// "这个窗口算不算一个应用窗口"的判据（<see cref="WindowRules.LooksLikeAppWindow"/>）。
/// 样例值全部来自 2026-12-13 现场实测的窗口样式，别随手改成理想化的数字。
/// </summary>
public class WindowRulesTests
{
    // NeriPlayer 桌面歌词挂件：TOOLWINDOW|NOACTIVATE|LAYERED|TRANSPARENT，15×15，有标题
    const long WidgetStyle = 0x080800A0;
    // Dock 自己（以及任何透明浮层）：TOOLWINDOW|NOACTIVATE|LAYERED|TOPMOST
    const long OverlayStyle = 0x08080088;
    // 普通应用窗（DeepSeek Harness 实测 0x00200100）：没有工具窗/不可激活位
    const long AppStyle = 0x00200100;
    // 自己声明过要上任务栏（WS_EX_APPWINDOW）
    const long AppWindowStyle = 0x00040000;

    [Fact]
    public void Desktop_widget_window_is_not_an_app_window()
    {
        // 这就是"无窗口桌面 Dock 不能常驻"的元凶：有标题、可见、尺寸非零，但它是工具窗 + 不可激活
        Assert.False(WindowRules.LooksLikeAppWindow(WidgetStyle, owned: false, hasTitle: true,
            cloaked: false, width: 15, height: 15));
    }

    [Fact]
    public void Dock_own_overlay_windows_are_not_app_windows()
    {
        Assert.False(WindowRules.LooksLikeAppWindow(OverlayStyle, owned: false, hasTitle: true,
            cloaked: false, width: 1707, height: 162));
    }

    [Fact]
    public void Normal_app_window_counts()
    {
        Assert.True(WindowRules.LooksLikeAppWindow(AppStyle, owned: false, hasTitle: true,
            cloaked: false, width: 1294, height: 829));
    }

    [Fact]
    public void Cloaked_window_does_not_count()
    {
        // 已挂起 / 在别的虚拟桌面上：屏幕上根本看不见
        Assert.False(WindowRules.LooksLikeAppWindow(AppStyle, owned: false, hasTitle: true,
            cloaked: true, width: 1294, height: 829));
    }

    [Fact]
    public void Owned_window_does_not_count_unless_it_asks_for_the_taskbar()
    {
        // 对话框/附属窗跟着宿主一起看
        Assert.False(WindowRules.LooksLikeAppWindow(AppStyle, owned: true, hasTitle: true,
            cloaked: false, width: 400, height: 300));
        // 自己声明 WS_EX_APPWINDOW 的，工具窗/被拥有规则让路
        Assert.True(WindowRules.LooksLikeAppWindow(AppWindowStyle, owned: true, hasTitle: false,
            cloaked: false, width: 400, height: 300));
    }

    [Fact]
    public void Untitled_helper_window_does_not_count()
    {
        Assert.False(WindowRules.LooksLikeAppWindow(AppStyle, owned: false, hasTitle: false,
            cloaked: false, width: 800, height: 600));
    }

    [Fact]
    public void Zero_sized_shadow_window_does_not_count()
    {
        // Electron 的 OleDdeWndClass、Qt 的 QWindowIcon 影子窗：点了没反应，不能算"有应用窗口"
        Assert.False(WindowRules.LooksLikeAppWindow(WidgetStyle, owned: false, hasTitle: true,
            cloaked: false, width: 0, height: 0));
        Assert.False(WindowRules.LooksLikeAppWindow(WidgetStyle, owned: false, hasTitle: true,
            cloaked: false, width: 0, height: 26));
    }

    [Fact]
    public void Steam_toast_is_not_a_desktop_window()
    {
        // 实测：steamwebhelper 的 SDL_app 提示条 237×39，带 WS_EX_APPWINDOW（0x02040100，另有 NOREDIRECTIONBITMAP），
        // 样式规则全放过 → 只能靠桌面判定的最小尺寸挡住，否则空桌面上它一弹就把桌面锁打掉（Dock 忽隐忽现）。
        const long steamStyle = 0x02040100;
        Assert.True(WindowRules.LooksLikeAppWindow(steamStyle, owned: false, hasTitle: true,
            cloaked: false, width: 237, height: 39));   // 结构上确实是"窗口"
        Assert.False(WindowRules.LooksLikeAppWindow(steamStyle, owned: false, hasTitle: true,
            cloaked: false, width: 237, height: 39,
            WindowRules.MinDesktopWidth, WindowRules.MinDesktopHeight));   // 但不是"桌面上的应用窗口"
        // 同一个进程的主窗口（1280×800）照旧算
        Assert.True(WindowRules.LooksLikeAppWindow(steamStyle, owned: false, hasTitle: true,
            cloaked: false, width: 1280, height: 800,
            WindowRules.MinDesktopWidth, WindowRules.MinDesktopHeight));
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("Shell_TrayWnd")]
    [InlineData("MSCTFIME UI")]
    public void Shell_and_input_classes_are_ignored(string cls)
    {
        Assert.True(WindowRules.IsIgnoredClass(cls));
    }

    [Theory]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("HwndWrapper[MacDock;;x]")]
    [InlineData("moe.ouom.neriplayer.desktop-sic")]   // 挂件靠样式规则挡，不靠类名
    public void Real_classes_are_not_ignored(string cls)
    {
        Assert.False(WindowRules.IsIgnoredClass(cls));
        Assert.False(WindowRules.IsIgnoredClass(null));
    }
}

using System.IO;
using System.Xml;
using MacDock.Core;

namespace MacDock.Tests;

public class NotificationAndAutostartTests
{
    static string ParseAndGetText(string xml)
    {
        var doc = new XmlDocument();
        doc.LoadXml(xml); // XML 非法时这里直接抛异常，测试随之失败
        var nodes = doc.SelectNodes("//text");
        Assert.NotNull(nodes);
        Assert.Equal(2, nodes!.Count);
        return (nodes[0]?.InnerText ?? "") + "|" + (nodes[1]?.InnerText ?? "");
    }

    [Fact]
    public void Toast_xml_escapes_markup_and_keeps_unicode_and_placeholders()
    {
        string xml = DndNotifier.BuildToastXml("Game <Mode> & A", "On · 游戏 \"测试\" {0} 🎮");
        string text = ParseAndGetText(xml);
        Assert.StartsWith("Game <Mode> & A|", text);
        Assert.Contains("🎮", text);
        Assert.Contains("{0}", text);
    }

    [Fact]
    public void Toast_xml_strips_illegal_control_characters_and_unpaired_surrogates()
    {
        string dirty = "标题\u0001\u0008\u000B尾部" + '\uD800' + "完";
        string xml = DndNotifier.BuildToastXml(dirty, "body\nline2");
        string text = ParseAndGetText(xml);
        Assert.StartsWith("标题尾部完|body\nline2", text);
    }

    [Fact]
    public void Failed_game_mode_toast_is_not_marked_as_announced()
    {
        var tracker = new GameModeNoticeTracker();
        tracker.Seed(false);

        Assert.True(tracker.ShouldNotify(manual: false, on: true));
        // 第一次发送失败：不调用 RecordSuccess，下一次仍然认为需要通知
        Assert.False(tracker.IsInSync(true));
        Assert.True(tracker.ShouldNotify(manual: false, on: true));

        tracker.RecordSuccess(true);
        Assert.True(tracker.IsInSync(true));
        Assert.False(tracker.ShouldNotify(manual: false, on: true)); // 已成功且状态没变，不重复弹
        Assert.True(tracker.ShouldNotify(manual: true, on: true));   // 手动切换仍允许弹
    }

    [Fact]
    public void Game_mode_toast_retry_backoff_stops_after_two_retries()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), GameModeNoticeTracker.NextRetryDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(60), GameModeNoticeTracker.NextRetryDelay(2));
        Assert.Null(GameModeNoticeTracker.NextRetryDelay(3));
        Assert.Null(GameModeNoticeTracker.NextRetryDelay(0));
    }

    [Theory]
    [InlineData(@"D:\MacDock\MacDock.exe", "--autostart", true)]
    [InlineData("\"D:\\MacDock\\MacDock.exe\"", " --autostart ", true)]
    [InlineData("d:\\macdock\\macdock.exe", "--autostart", true)]
    [InlineData(@"D:\MacDock\Other.exe", "--autostart", false)]
    [InlineData(@"D:\MacDock\MacDock.exe", "", false)]
    [InlineData(@"D:\MacDock\MacDock.exe", "--autostart --extra", false)]
    public void Task_action_matching_requires_current_exe_and_exact_autostart_arg(string path, string args, bool expected)
    {
        Assert.Equal(expected, AutoStart.IsTaskActionMatching(path, args, @"D:\MacDock\MacDock.exe"));
    }
}

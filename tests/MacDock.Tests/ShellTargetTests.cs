using System.IO;
using MacDock.Core;

namespace MacDock.Tests;

/// <summary>
/// 拖放 / 命令行给进来的目标怎么规范化。<c>shell:AppsFolder\…</c> 是打包应用（Store / MSIX）
/// 唯一能启动的形式：它们的 exe 在 WindowsApps 里，直接 CreateProcess 会失败。
/// </summary>
public class ShellTargetTests
{
    [Fact]
    public void A_bare_aumid_becomes_an_apps_folder_parsing_name()
    {
        // 从开始菜单把 ChatGPT 拖出来，shell 给的就是这串裸 AUMID
        Assert.Equal(@"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App",
            ShellItems.NormalizeAppTarget("OpenAI.Codex_2p2nqsd0c76g0!App"));
    }

    [Fact]
    public void Quotes_and_spaces_around_a_dropped_aumid_are_trimmed()
    {
        Assert.Equal(@"shell:AppsFolder\Claude_pzs8sxrjxfjjc!Claude",
            ShellItems.NormalizeAppTarget("  \"Claude_pzs8sxrjxfjjc!Claude\"  "));
    }

    [Theory]
    [InlineData(@"shell:AppsFolder\MSEdge")]
    [InlineData(@"C:\Program Files\Fake Test App\fake.exe")]   // 不是 AUMID，原样留着
    [InlineData(@"C:\no-such-folder")]
    [InlineData("")]
    public void Other_targets_are_left_alone(string target)
    {
        Assert.Equal(target.Trim().Trim('"'), ShellItems.NormalizeAppTarget(target));
    }

    [Fact]
    public void A_real_file_containing_a_bang_is_not_taken_for_an_aumid()
    {
        // 名字里带 ! 的文件确实存在：带文件的路径不该被当成 AUMID
        var file = Path.Combine(Path.GetTempPath(), "macdock-bang!test.txt");
        File.WriteAllText(file, "x");
        try
        {
            Assert.Equal(file, ShellItems.NormalizeAppTarget(file));
        }
        finally
        {
            File.Delete(file);
        }
    }
}

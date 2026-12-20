using MacDock.Core;

namespace MacDock.Tests;

public class ProcessTreeTests
{
    static ProcessTree Tree() => new(new Dictionary<uint, ProcessTree.Node>
    {
        [100] = new(10, "BandicamPortable.exe"),
        [200] = new(100, "bdcam.exe"),
        [300] = new(10, "ZCode.exe"),
    });

    [Fact]
    public void Root_process_matches_directly()
    {
        Assert.True(Tree().Matches(100, new HashSet<uint> { 100 }, null));
    }

    [Fact]
    public void Child_process_matches_through_root_pid()
    {
        // 提权重启后的真正窗口属于子进程 bdcam.exe，根 PID 是 BandicamPortable
        Assert.True(Tree().Matches(200, new HashSet<uint> { 100 }, null));
    }

    [Fact]
    public void Grandchild_matches_through_process_tree()
    {
        var tree = new ProcessTree(new Dictionary<uint, ProcessTree.Node>
        {
            [100] = new(10, "launcher.exe"),
            [200] = new(100, "helper.exe"),
            [300] = new(200, "app.exe"),
        });
        Assert.True(tree.Matches(300, new HashSet<uint> { 100 }, null));
    }

    [Fact]
    public void Root_exe_name_is_fallback_when_pid_is_unknown()
    {
        // 少数 shell 提权启动拿不到 hProcess：沿父进程链按根 exe 名匹配
        Assert.True(Tree().Matches(200, null, "BandicamPortable.exe"));
    }

    [Fact]
    public void Unrelated_windows_do_not_match()
    {
        Assert.False(Tree().Matches(300, new HashSet<uint> { 100 }, "BandicamPortable.exe"));
        Assert.False(Tree().Matches(999, new HashSet<uint> { 100 }, "BandicamPortable.exe"));
    }

    [Fact]
    public void Exe_name_fallback_is_not_used_when_root_pid_is_known()
    {
        // 根 PID 已拿到时只认进程树，避免另一个同名的 launcher.exe 误停呼吸
        var tree = new ProcessTree(new Dictionary<uint, ProcessTree.Node>
        {
            [100] = new(10, "launcher.exe"),
            [400] = new(10, "launcher.exe"),
        });
        Assert.False(tree.Matches(400, new HashSet<uint> { 100 }, "launcher.exe"));
    }

    [Fact]
    public void Parent_cycle_terminates()
    {
        var tree = new ProcessTree(new Dictionary<uint, ProcessTree.Node>
        {
            [1] = new(2, "a.exe"),
            [2] = new(1, "b.exe"),
        });
        Assert.False(tree.Matches(1, new HashSet<uint> { 9 }, null));
    }

    [Fact]
    public void Launch_tree_is_alive_while_root_or_child_exists()
    {
        var roots = new HashSet<uint> { 100 };
        Assert.True(Tree().IsAlive(roots, null));
        // 启动器根进程退出、子进程还在：ProcessTree 的父链仍指向根 PID，仍算活
        var childOnly = new ProcessTree(new Dictionary<uint, ProcessTree.Node>
        {
            [200] = new(100, "bdcam.exe"),
        });
        Assert.True(childOnly.IsAlive(roots, null));
    }

    [Fact]
    public void Launch_tree_is_dead_when_no_root_or_descendant_remains()
    {
        var onlyUnrelated = new ProcessTree(new Dictionary<uint, ProcessTree.Node>
        {
            [300] = new(10, "ZCode.exe"),
        });
        Assert.False(onlyUnrelated.IsAlive(new HashSet<uint> { 100 }, null));
        Assert.False(Tree().IsAlive(null, null));
    }
}

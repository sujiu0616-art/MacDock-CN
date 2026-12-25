using System.IO;
using System.Text.Json;
using MacDock.Core;

namespace MacDock.Tests;

// 这些测试通过 HomeOverrideForTests 改变全局数据目录，必须放在同一个不并行集合里。
[Collection("ConfigIo")]
public class ConfigPersistenceTests : IDisposable
{
    readonly string _dir;
    readonly string? _previousOverride;

    public ConfigPersistenceTests()
    {
        _previousOverride = DockConfig.HomeOverrideForTests;
        _dir = Path.Combine(Path.GetTempPath(), "macdock-cfg-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        DockConfig.HomeOverrideForTests = _dir;
    }

    public void Dispose()
    {
        DockConfig.HomeOverrideForTests = _previousOverride;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    static string SeedConfig(int itemCount = 1)
    {
        Assert.True(DockConfig.TryUpdate(config =>
        {
            config.Items.Clear();
            for (int i = 0; i < itemCount; i++)
                config.Items.Add(new DockItemConfig { Name = $"App{i}", Target = $@"C:\seed\app{i}.exe" });
            return true;
        }));
        return File.ReadAllText(DockConfig.FilePath);
    }

    static string ExeInSystem32(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);

    [Fact]
    public void Corrupt_json_is_backed_up_before_a_fresh_config_is_written()
    {
        Directory.CreateDirectory(DockConfig.Folder);
        const string corrupt = "{ \"Settings\": { \"IconSize\": 50, broken json ";
        File.WriteAllText(DockConfig.FilePath, corrupt);

        var loaded = DockConfig.LoadOrCreate();

        Assert.False(loaded.IsDegradedUnsaved);
        var backups = Directory.GetFiles(DockConfig.Folder, "config.corrupt-*.json");
        string backup = Assert.Single(backups);
        Assert.Equal(corrupt, File.ReadAllText(backup));

        var roundTrip = JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(DockConfig.FilePath));
        Assert.NotNull(roundTrip);
        Assert.NotEmpty(roundTrip!.Items); // 默认清单已写入
    }

    [Fact]
    public void Locked_config_is_never_overwritten_and_blocks_updates()
    {
        string original = SeedConfig(3);
        using var hold = new FileStream(DockConfig.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);

        var degraded = DockConfig.LoadOrCreate();
        Assert.True(degraded.IsDegradedUnsaved);
        Assert.False(DockConfig.TryUpdate(c => { c.Items.Clear(); return true; }));
        Assert.False(PinnedEntries.Pin([ExeInSystem32("notepad.exe")]) >= 0);

        hold.Dispose();
        Assert.Equal(original, File.ReadAllText(DockConfig.FilePath));
    }

    [Fact]
    public async Task Concurrent_updates_from_parallel_threads_do_not_lose_items()
    {
        SeedConfig(0);
        const int workers = 12, perWorker = 10;
        var tasks = Enumerable.Range(0, workers).Select(w => Task.Run(() =>
        {
            for (int i = 0; i < perWorker; i++)
            {
                string tag = $"w{w}-i{i}";
                bool ok = DockConfig.TryUpdate(c =>
                {
                    c.Items.Add(new DockItemConfig { Name = tag, Target = $@"C:\concurrent\{tag}.exe" });
                    return true;
                }, TimeSpan.FromSeconds(15));
                Assert.True(ok, $"TryUpdate failed for {tag}");
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        var loaded = DockConfig.LoadOrCreate();
        Assert.Equal(workers * perWorker, loaded.Items.Count);
        Assert.Equal(workers * perWorker, loaded.Items.Select(i => i.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Empty(Directory.GetFiles(DockConfig.Folder, "config.*.tmp"));
    }

    [Fact]
    public void Settings_only_update_does_not_clobber_externally_added_items()
    {
        var stale = SeedConfig(2); // 外部写入前读到的旧快照
        _ = stale;
        Assert.True(DockConfig.TryUpdate(c =>
        {
            c.Items.Add(new DockItemConfig { Name = "External", Target = @"C:\external\new.exe" });
            return true;
        }));

        // 模拟 DockWindow.ApplySettings 的增量写法：只改 Settings，不拿旧快照盖整份文件
        Assert.True(DockConfig.TryUpdate(c => { c.Settings.IconSize = 64; c.Settings.MagnifiedSize = 80; return true; }));

        var loaded = DockConfig.LoadOrCreate();
        Assert.Contains(loaded.Items, i => i.Target == @"C:\external\new.exe");
        Assert.Equal(3, loaded.Items.Count);
        Assert.Equal(64, loaded.Settings.IconSize);
        Assert.Equal(80, loaded.Settings.MagnifiedSize);
    }

    [Fact]
    public void Pinned_entries_only_report_success_after_the_file_is_saved()
    {
        SeedConfig(1);
        string notepad = ExeInSystem32("notepad.exe");

        int added = PinnedEntries.Pin([notepad]);
        Assert.True(added >= 1); // 可能已在内置默认里为 0，再测移除与新增失败分支
        using (new FileStream(DockConfig.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(PinnedEntries.Unpin(notepad)); // 存盘失败必须返回 false，不能报成功
        }

        // 确认锁释放后还能正常删掉并落盘
        Assert.True(PinnedEntries.Unpin(notepad) || PinnedEntries.Find(DockConfig.LoadOrCreate(), notepad) is null);
        Assert.DoesNotContain(DockConfig.LoadOrCreate().Items, i => AppTargets.Same(i.Target, notepad));
    }

    [Fact]
    public void CopyFrom_updates_in_place_so_open_settings_window_keeps_the_same_reference()
    {
        SeedConfig(1);
        var current = DockConfig.LoadOrCreate();
        var settingsRef = current.Settings;
        var incoming = new DockConfig { Settings = new DockSettings { IconSize = 52, Position = "bottom" } };
        incoming.Items.Add(new DockItemConfig { Name = "New", Target = @"C:\new.exe" });

        current.CopyFrom(incoming);

        Assert.Same(settingsRef, current.Settings);
        Assert.Equal(52, settingsRef.IconSize);
        Assert.Equal("bottom", settingsRef.Position);
        Assert.Single(current.Items);
    }
}

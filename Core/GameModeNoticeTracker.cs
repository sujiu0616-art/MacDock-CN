namespace MacDock.Core;

/// <summary>
/// 勿扰通知的“成功发出才算已告知”状态机（纯逻辑、可单测）。
/// 旧实现先把 _announcedGameMode 置成目标状态再发通知：一旦发送失败，状态已经被吞掉，永远不会补弹。
/// </summary>
internal sealed class GameModeNoticeTracker
{
    bool _seeded;
    bool _lastSuccess;

    public void Seed(bool on)
    {
        _seeded = true;
        _lastSuccess = on;
    }

    public bool IsInSync(bool on) => _seeded && _lastSuccess == on;

    public bool ShouldNotify(bool manual, bool on)
    {
        if (!_seeded) return false;
        return manual || on != _lastSuccess;
    }

    public void RecordSuccess(bool on)
    {
        _seeded = true;
        _lastSuccess = on;
    }

    /// <summary>失败次数对应的下一次自动重试延迟；返回 null 表示不再自动重试，等下次状态变化或手动切换。</summary>
    public static TimeSpan? NextRetryDelay(int failureCount) => failureCount switch
    {
        1 => TimeSpan.FromSeconds(15),
        2 => TimeSpan.FromSeconds(60),
        _ => null,
    };
}

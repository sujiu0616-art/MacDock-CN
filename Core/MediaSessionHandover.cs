namespace MacDock.Core;

/// <summary>
/// SMTC sessions are often torn down and recreated during a song change or a browser page switch.
/// A departing session keeps its route id for a short window so its replacement of the same app can
/// inherit the on-screen song/artwork instead of flashing empty or jumping to another player.
/// </summary>
internal sealed class MediaSessionHandover
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(1.5);
    readonly List<(string Id, string AppId, DateTimeOffset Until)> _departed = [];

    public void Depart(string id, string appId, DateTimeOffset now)
    {
        _departed.RemoveAll(d => d.Id == id);
        _departed.Add((id, appId, now + Hold));
    }

    public string? Claim(string appId, DateTimeOffset now)
    {
        Expire(now);
        int index = _departed.FindLastIndex(d => string.Equals(d.AppId, appId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return null;
        string id = _departed[index].Id;
        _departed.RemoveAt(index);
        return id;
    }

    public bool Holds(string id, DateTimeOffset now)
    {
        Expire(now);
        return _departed.Any(d => d.Id == id);
    }

    public DateTimeOffset? NextExpiry => _departed.Count == 0 ? null : _departed.Min(d => d.Until);

    void Expire(DateTimeOffset now) => _departed.RemoveAll(d => d.Until <= now);
}

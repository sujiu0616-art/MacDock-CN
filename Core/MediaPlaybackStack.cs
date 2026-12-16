namespace MacDock.Core;

internal sealed record MediaStackDecision(string? Current, string? Started, DateTimeOffset? RecheckAt);

/// <summary>
/// Picks which reported SMTC source stays on screen. The newest source that started playing wins;
/// a source that stops briefly (buffering, changing songs) keeps its place for a short grace period.
/// </summary>
internal sealed class MediaPlaybackStack
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);

    sealed class Entry
    {
        public string SourceAppId = "";
        public long Order;
        public bool Playing;
        public DateTimeOffset? StoppedAt;
    }

    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    long _next;

    public bool BrieflyStopped(string id, DateTimeOffset now) =>
        _entries.TryGetValue(id, out var entry) && !entry.Playing
        && entry.StoppedAt is { } stopped && now - stopped <= Grace;

    public MediaStackDecision Update(IReadOnlyList<MediaTrack> tracks, DateTimeOffset now, string? systemCurrent = null, string? previous = null)
    {
        var live = tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var vanished = _entries.Where(e => !live.Contains(e.Key)).Select(e => (e.Key, e.Value)).ToList();
        foreach (var (id, _) in vanished) _entries.Remove(id);

        string? started = null;
        foreach (var track in tracks.OrderBy(t => string.Equals(t.Id, systemCurrent, StringComparison.Ordinal)))
        {
            bool playing = track.State == MediaPlaybackState.Playing;
            if (!_entries.TryGetValue(track.Id, out var entry))
            {
                // A route id can move from a vanished session to its replacement of the same app.
                int inherited = vanished.FindIndex(v => string.Equals(v.Value.SourceAppId, track.SourceAppId, StringComparison.OrdinalIgnoreCase)
                                                        && !live.Contains(v.Key));
                if (inherited >= 0)
                {
                    entry = vanished[inherited].Value;
                    _entries.Remove(vanished[inherited].Key);
                    vanished.RemoveAt(inherited);
                }
                else entry = new Entry { SourceAppId = track.SourceAppId };
                _entries[track.Id] = entry;
            }
            entry.SourceAppId = track.SourceAppId;
            if (playing && !entry.Playing)
            {
                bool resumedInGrace = entry.StoppedAt is { } stopped && now - stopped <= Grace;
                if (!resumedInGrace) entry.Order = ++_next;
                entry.StoppedAt = null;
                started = track.Id;
            }
            else if (!playing && entry.Playing)
            {
                entry.StoppedAt = now;
            }
            entry.Playing = playing;
        }

        bool Held(Entry entry) => entry.Playing || entry.StoppedAt is { } stopped && now - stopped <= Grace;
        var active = tracks.Where(t => Held(_entries[t.Id])).OrderByDescending(t => _entries[t.Id].Order).FirstOrDefault();
        string? current = active?.Id
            ?? (previous is not null && _entries.ContainsKey(previous) ? previous : null)
            ?? tracks.OrderByDescending(t => _entries[t.Id].Order).Select(t => t.Id).FirstOrDefault();
        var recheck = _entries.Values
            .Where(e => !e.Playing && e.StoppedAt is { } stopped && now - stopped <= Grace)
            .Select(e => (DateTimeOffset?)(e.StoppedAt!.Value + Grace))
            .Min();
        return new MediaStackDecision(current, started, recheck);
    }

    public void Clear() => _entries.Clear();
}

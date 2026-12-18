namespace MacDock.Core;

internal enum MediaArtworkDecision { Accept, AcceptProvisional, RetryLater }

/// <summary>
/// Guards against a player's stale thumbnail surviving into the next song (common when a title
/// changes before the artwork does). A byte-identical image is accepted immediately only when it
/// comes from another app; during a track change it waits a short grace period.
///
/// Some players (Kugou) report the cover in two steps: a transitional image at the title change and
/// the real one a few hundred milliseconds later, and in between they can report the previous
/// track's final cover. So an image accepted while a track change is still settling is only
/// provisional: the service keeps looking and swaps to anything that arrives later.
/// </summary>
internal sealed class MediaArtworkGuard
{
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(1200);
    /// <summary>After a track change, artwork accepted within this window may still be replaced.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    // Offsets from the track change at which artwork is re-read: short ones catch the two-step
    // cover swap, longer ones cover players that change the thumbnail without raising an event.
    public static readonly TimeSpan[] Watch =
    [
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromMilliseconds(1200),
        TimeSpan.FromMilliseconds(2500),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
    ];

    ulong? _lastHash;
    string _lastApp = "";
    string _lastAlbum = "";
    DateTimeOffset _trackChangedAt = DateTimeOffset.MinValue;

    public void NewTrack(DateTimeOffset now) => _trackChangedAt = now;

    public MediaArtworkDecision Evaluate(ulong hash, string appId, string album, DateTimeOffset now)
    {
        if (_lastHash is not { } previous) return MediaArtworkDecision.Accept;
        if (hash != previous) return MediaArtworkDecision.Accept;
        if (!string.Equals(appId, _lastApp, StringComparison.OrdinalIgnoreCase)) return MediaArtworkDecision.Accept;
        if (now - _trackChangedAt < Hold) return MediaArtworkDecision.RetryLater;
        if (string.Equals(album, _lastAlbum, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(album))
            return MediaArtworkDecision.AcceptProvisional;
        return MediaArtworkDecision.RetryLater;
    }

    /// <summary>Next re-check time for a provisional cover, or null once the schedule is used up.</summary>
    public static DateTimeOffset? NextWatch(DateTimeOffset trackChangedAt, ref int index)
    {
        if (index >= Watch.Length) return null;
        return trackChangedAt + Watch[index++];
    }

    public void Accepted(ulong hash, string appId, string album)
    {
        _lastHash = hash;
        _lastApp = appId;
        _lastAlbum = album;
    }
}

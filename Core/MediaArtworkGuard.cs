namespace MacDock.Core;

internal enum MediaArtworkDecision { Accept, RetryLater }

/// <summary>
/// Guards against a player's stale thumbnail surviving into the next song (common when a title
/// changes before the artwork does). A byte-identical image is accepted immediately only when it
/// comes from another app or the same album; during a track change it waits a short grace period.
/// </summary>
internal sealed class MediaArtworkGuard
{
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(1200);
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
        if (now - _trackChangedAt >= Hold
            && (string.Equals(album, _lastAlbum, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(album)))
            return MediaArtworkDecision.Accept;
        return MediaArtworkDecision.RetryLater;
    }

    public void Accepted(ulong hash, string appId, string album)
    {
        _lastHash = hash;
        _lastApp = appId;
        _lastAlbum = album;
    }
}

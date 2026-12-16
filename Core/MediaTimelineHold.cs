namespace MacDock.Core;

/// <summary>
/// Players frequently omit or briefly clear their SMTC timeline while moving to the next song.
/// If the island collapsed the progress row immediately, the expanded card would jump in height.
/// Keep the row's room for two seconds when a route that used to report a timeline loses it.
/// </summary>
internal sealed class MediaTimelineHold
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(2);
    MediaTrack? _last;
    DateTimeOffset _until;

    public DateTimeOffset UntilAt(DateTimeOffset now) => _last is not null && _until > now ? _until : default;

    public void Observe(MediaTrack? track, DateTimeOffset now)
    {
        if (track is null || track.HasTimeline || _last is null || !string.Equals(_last.Id, track.Id, StringComparison.Ordinal))
        {
            _until = default;
        }
        else if (_last.HasTimeline)
        {
            _until = now + Hold;
        }
        else
        {
            _until = default;
        }
        _last = track;
    }

    public bool Holds(DateTimeOffset now) => _last is not null && _until > now;
}

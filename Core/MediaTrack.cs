namespace MacDock.Core;

internal enum MediaPlaybackState { Unknown, Stopped, Paused, Playing }

/// <summary>
/// One read of an SMTC session, reduced to the capabilities the island can actually offer.
/// No player-specific fields: missing timeline or missing controls stay missing instead of being guessed.
/// </summary>
internal sealed record MediaTrack
{
    public string Id { get; init; } = "";
    public string SourceAppId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public MediaPlaybackState State { get; init; }

    public bool CanToggle { get; init; }
    public bool CanPrevious { get; init; }
    public bool CanNext { get; init; }
    public bool CanSeek { get; init; }

    public bool TimelineKnown { get; init; }
    public TimeSpan TimelineStart { get; init; }
    public TimeSpan Duration { get; init; }
    /// <summary>Position relative to <see cref="TimelineStart"/>, at <see cref="PositionAt"/>.</summary>
    public TimeSpan ReportedPosition { get; init; }
    public DateTimeOffset PositionAt { get; init; }
    public double PlaybackRate { get; init; } = 1;

    public bool HasTimeline => TimelineKnown && Duration > TimeSpan.Zero;

    /// <summary>Title + artist only; late album/artist fills are not treated as a new song.</summary>
    public string Identity => MetadataIdentity(Title, Artist);

    public static string MetadataIdentity(string? title, string? artist) =>
        (title ?? "").Trim().ToLowerInvariant() + "\u001f" + (artist ?? "").Trim().ToLowerInvariant();

    /// <summary>Extrapolates from the last reported timeline sample; paused/stopped tracks do not advance.</summary>
    public TimeSpan PositionAtNow(DateTimeOffset now)
    {
        if (!HasTimeline) return TimeSpan.Zero;
        var position = ReportedPosition;
        if (State == MediaPlaybackState.Playing && PositionAt.Year > 2001)
        {
            double elapsed = (now - PositionAt).TotalSeconds;
            if (elapsed > 0)
                position += TimeSpan.FromSeconds(elapsed * (double.IsFinite(PlaybackRate) && PlaybackRate > 0 ? PlaybackRate : 1));
        }
        if (position < TimeSpan.Zero) return TimeSpan.Zero;
        return position > Duration ? Duration : position;
    }

    /// <summary>Absolute SMTC presentation timestamp to pass to TryChangePlaybackPositionAsync.</summary>
    public long? SeekPositionTicks(double fraction)
    {
        if (!HasTimeline) return null;
        double clamped = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        return (TimelineStart + TimeSpan.FromTicks((long)(Duration.Ticks * clamped))).Ticks;
    }
}

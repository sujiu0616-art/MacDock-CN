using MacDock.Core;

namespace MacDock.Tests;

public class MediaStabilityTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 2, 0, 0, TimeSpan.FromHours(8));

    static MediaTrack Track(string id, string app, MediaPlaybackState state, string title = "Song", string artist = "Artist") => new()
    {
        Id = id, SourceAppId = app, Title = title, Artist = artist, State = state,
    };

    [Fact]
    public void Timeline_position_extrapolates_only_while_playing_and_stays_clamped()
    {
        var playing = new MediaTrack
        {
            State = MediaPlaybackState.Playing, TimelineKnown = true, Duration = TimeSpan.FromSeconds(100),
            ReportedPosition = TimeSpan.FromSeconds(10), PositionAt = T0, PlaybackRate = 2,
        };
        Assert.Equal(TimeSpan.FromSeconds(16), playing.PositionAtNow(T0.AddSeconds(3)));
        Assert.Equal(TimeSpan.FromSeconds(100), playing.PositionAtNow(T0.AddSeconds(100)));
        Assert.Equal(TimeSpan.FromSeconds(10), (playing with { State = MediaPlaybackState.Paused }).PositionAtNow(T0.AddSeconds(3)));
        Assert.Equal(TimeSpan.Zero, (playing with { TimelineKnown = false }).PositionAtNow(T0.AddSeconds(3)));
    }

    [Fact]
    public void Seek_target_is_absolute_smtc_timeline_ticks()
    {
        var track = new MediaTrack
        {
            TimelineKnown = true, TimelineStart = TimeSpan.FromSeconds(5), Duration = TimeSpan.FromSeconds(100),
        };
        Assert.Equal((TimeSpan.FromSeconds(55)).Ticks, track.SeekPositionTicks(0.5));
        Assert.Equal(TimeSpan.FromSeconds(5).Ticks, track.SeekPositionTicks(-2));
        Assert.Null((track with { TimelineKnown = false }).SeekPositionTicks(0.5));
    }

    [Fact]
    public void Departing_session_handover_is_claimed_only_by_the_same_app_within_its_window()
    {
        var handover = new MediaSessionHandover();
        handover.Depart("smtc:old", "app:browser", T0);
        Assert.Null(handover.Claim("app:other", T0.AddMilliseconds(200)));
        Assert.Equal("smtc:old", handover.Claim("APP:BROWSER", T0.AddMilliseconds(300)));
        Assert.Null(handover.Claim("app:browser", T0.AddMilliseconds(400)));

        handover.Depart("smtc:late", "app:browser", T0);
        Assert.False(handover.Holds("smtc:late", T0 + MediaSessionHandover.Hold + TimeSpan.FromMilliseconds(1)));
        Assert.Null(handover.Claim("app:browser", T0 + MediaSessionHandover.Hold + TimeSpan.FromMilliseconds(2)));
    }

    [Fact]
    public void Newest_playing_source_stays_during_brief_pause_then_falls_back_to_older_playing_one()
    {
        var stack = new MediaPlaybackStack();
        var a = Track("a", "app:a", MediaPlaybackState.Playing);
        var b = Track("b", "app:b", MediaPlaybackState.Playing);
        Assert.Equal("a", stack.Update([a], T0).Current);
        Assert.Equal("b", stack.Update([a, b], T0.AddSeconds(1)).Current);

        var bPaused = b with { State = MediaPlaybackState.Paused };
        var held = stack.Update([a, bPaused], T0.AddSeconds(2));
        Assert.Equal("b", held.Current);
        Assert.Equal(T0.AddSeconds(5), held.RecheckAt);
        Assert.Equal("b", stack.Update([a, bPaused], T0.AddSeconds(4).AddMilliseconds(900)).Current);
        Assert.Equal("a", stack.Update([a, bPaused], T0.AddSeconds(5).AddMilliseconds(1)).Current);
    }

    [Fact]
    public void Brief_pause_and_resume_does_not_promote_an_older_source_over_a_newer_one()
    {
        var stack = new MediaPlaybackStack();
        var a = Track("a", "app:a", MediaPlaybackState.Playing);
        var b = Track("b", "app:b", MediaPlaybackState.Playing);
        var c = Track("c", "app:c", MediaPlaybackState.Playing);
        stack.Update([a], T0);
        stack.Update([a, b], T0.AddSeconds(1));
        Assert.Equal("c", stack.Update([a, b, c], T0.AddSeconds(2)).Current);

        var bPaused = b with { State = MediaPlaybackState.Paused };
        stack.Update([a, bPaused, c], T0.AddSeconds(3));
        var resumed = stack.Update([a, b, c], T0.AddSeconds(4));
        Assert.Equal("c", resumed.Current);
        Assert.False(stack.BrieflyStopped("b", T0.AddSeconds(4).AddMilliseconds(500)));
    }

    [Fact]
    public void When_every_source_is_paused_the_previous_one_stays_on_screen()
    {
        var stack = new MediaPlaybackStack();
        var a = Track("a", "app:a", MediaPlaybackState.Paused);
        var b = Track("b", "app:b", MediaPlaybackState.Paused);
        var first = stack.Update([a, b], T0, previous: "a");
        Assert.Equal("a", first.Current);
        Assert.Equal("a", stack.Update([a, b], T0.AddSeconds(10), previous: "a").Current);
    }

    [Fact]
    public void Timeline_row_space_is_held_after_losing_a_previously_known_timeline()
    {
        var hold = new MediaTimelineHold();
        var withTimeline = new MediaTrack
        {
            Id = "route", Title = "Song A", State = MediaPlaybackState.Playing,
            TimelineKnown = true, Duration = TimeSpan.FromSeconds(100),
        };
        hold.Observe(withTimeline, T0);
        Assert.False(hold.Holds(T0.AddSeconds(1)));

        var gap = withTimeline with { TimelineKnown = false, Duration = TimeSpan.Zero };
        hold.Observe(gap, T0.AddSeconds(1));
        Assert.True(hold.Holds(T0.AddSeconds(2).AddMilliseconds(900)));
        Assert.Equal(T0.AddSeconds(3), hold.UntilAt(T0.AddSeconds(2)));
        Assert.False(hold.Holds(T0.AddSeconds(3).AddMilliseconds(1)));

        hold.Observe(withTimeline, T0.AddSeconds(4));
        Assert.False(hold.Holds(T0.AddSeconds(4).AddMilliseconds(1)));
    }

    [Fact]
    public void Timeline_row_is_not_reserved_for_a_route_that_never_reported_one()
    {
        var hold = new MediaTimelineHold();
        var noTimeline = new MediaTrack { Id = "route", Title = "Song", State = MediaPlaybackState.Playing };
        hold.Observe(noTimeline, T0);
        Assert.False(hold.Holds(T0.AddMilliseconds(100)));
    }

    [Fact]
    public void Repeated_artwork_is_held_during_the_hold_and_only_ever_a_stand_in_after_it()
    {
        var guard = new MediaArtworkGuard();
        guard.NewTrack(T0);
        Assert.Equal(MediaArtworkDecision.Accept, guard.Evaluate(7, "player", "album A", T0));
        guard.Accepted(7, "player", "album A");

        guard.NewTrack(T0.AddSeconds(1));
        Assert.Equal(MediaArtworkDecision.RetryLater, guard.Evaluate(7, "player", "album A", T0.AddSeconds(1).AddMilliseconds(500)));
        Assert.Equal(MediaArtworkDecision.AcceptProvisional, guard.Evaluate(7, "player", "album A", T0.AddSeconds(1) + MediaArtworkGuard.Hold));

        guard.NewTrack(T0.AddSeconds(2));
        Assert.Equal(MediaArtworkDecision.RetryLater, guard.Evaluate(7, "player", "album B", T0.AddSeconds(2) + MediaArtworkGuard.Hold + TimeSpan.FromMilliseconds(100)));
        Assert.Equal(MediaArtworkDecision.Accept, guard.Evaluate(8, "player", "album B", T0.AddSeconds(2).AddMilliseconds(200)));

        guard.Accepted(9, "cloudmusic.exe", "");
        guard.NewTrack(T0.AddSeconds(3));
        Assert.Equal(MediaArtworkDecision.RetryLater, guard.Evaluate(9, "cloudmusic.exe", "", T0.AddSeconds(3).AddMilliseconds(500)));
        Assert.Equal(MediaArtworkDecision.AcceptProvisional, guard.Evaluate(9, "cloudmusic.exe", "", T0.AddSeconds(3) + MediaArtworkGuard.Hold));
    }

    [Fact]
    public void Repeated_artwork_after_the_hold_is_a_stand_in_and_a_new_image_is_final()
    {
        var guard = new MediaArtworkGuard();
        guard.NewTrack(T0);
        Assert.Equal(MediaArtworkDecision.Accept, guard.Evaluate(7, "kugou", "", T0));
        guard.Accepted(7, "kugou", "");

        // 酷狗切歌时先换歌名、后换封面：过了宽限期还在报上一首的图，只能先当替身，不能当成这一首的定稿。
        guard.NewTrack(T0.AddSeconds(10));
        Assert.Equal(MediaArtworkDecision.AcceptProvisional, guard.Evaluate(7, "kugou", "", T0.AddSeconds(10) + MediaArtworkGuard.Hold));
        Assert.Equal(MediaArtworkDecision.AcceptProvisional, guard.Evaluate(7, "kugou", "", T0.AddSeconds(10) + MediaArtworkGuard.Hold + TimeSpan.FromSeconds(4)));
        // 真封面一到就是最终封面。
        Assert.Equal(MediaArtworkDecision.Accept, guard.Evaluate(8, "kugou", "", T0.AddSeconds(10) + MediaArtworkGuard.Hold + TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public void A_stand_in_cover_is_rechecked_a_bounded_number_of_times()
    {
        var watch = MediaArtworkGuard.Watch;
        Assert.InRange(watch.Length, 3, 6);
        Assert.True(MediaArtworkGuard.Settle > MediaArtworkGuard.Hold, "暂定窗口要盖过宽限期，否则替身一显示就被当成定稿");
        for (int i = 0; i < watch.Length; i++)
        {
            Assert.True(watch[i] > TimeSpan.Zero);
            Assert.True(watch[i] <= TimeSpan.FromSeconds(15), "复查窗口要有上限，不能整首歌都在重读封面");
            if (i > 0) Assert.True(watch[i] > watch[i - 1]);
        }
        Assert.True(watch[0] < TimeSpan.FromSeconds(1), "第一次复查要够早，才能接住播放器两步换封面时第二张图");

        int index = 0;
        foreach (var offset in watch) Assert.Equal(T0 + offset, MediaArtworkGuard.NextWatch(T0, ref index));
        Assert.Null(MediaArtworkGuard.NextWatch(T0, ref index));
        Assert.Null(MediaArtworkGuard.NextWatch(T0, ref index));
    }
}

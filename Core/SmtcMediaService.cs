using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace MacDock.Core;

/// <summary>
/// The generic Windows media source: only GlobalSystemMediaTransportControls sessions.
/// No per-player memory reads, debug ports, lyrics or liking. Every field in Current is either
/// reported by SMTC or explicitly marked unknown; commands are sent only when SMTC reports them supported.
/// </summary>
internal sealed class SmtcMediaService : IDisposable
{
    const int DebounceMs = 100;
    static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(1);
    static readonly TimeSpan ArtworkTimeout = TimeSpan.FromSeconds(2);
    static readonly int[] MetadataRetryDelaysMs = [250, 500, 1000, 1800, 3500];
    const uint MaxArtworkBytes = 16 * 1024 * 1024;

    sealed class RouteState
    {
        public Session Session = null!;
        public string Id = "";
        public string AppId = "";
        public string Title = "", Artist = "", Album = "";
        public MediaTrack? Track;
        public BitmapSource? Artwork;
        public bool HasArtworkForTrack;
        public bool ArtworkPending;
        public bool ArtworkRetried;
        public ulong? ArtworkHash;          // hash of the artwork shown for this track
        public bool ArtworkProvisional;     // it repeats the previous track's image: keep looking for the real one
        public DateTimeOffset ArtworkWatchAt = DateTimeOffset.MinValue;
        public int ArtworkWatchIndex;
        public int MetadataRevision;
        public int MetadataRetries;
        public int ArtworkGeneration;
        public MediaArtworkGuard ArtworkGuard = new();
        public DateTimeOffset TrackChangedAt = DateTimeOffset.MinValue;
    }

    readonly Dispatcher _ui;
    readonly DispatcherTimer _debounce;
    readonly DispatcherTimer _recheck;
    readonly DispatcherTimer _poll;
    readonly Dictionary<Session, RouteState> _routes = new();
    readonly Dictionary<string, RouteState> _departed = new(StringComparer.Ordinal);
    readonly MediaSessionHandover _handover = new();
    readonly MediaPlaybackStack _stack = new();

    GlobalSystemMediaTransportControlsSessionManager? _manager;
    bool _managerRequesting;
    bool _disposed, _reading, _again;
    DateTimeOffset _artworkRetryAt;
    string _loggedKey = "";

    public MediaTrack? Current { get; private set; }
    public BitmapSource? Artwork { get; private set; }
    public event Action? Changed;

    public SmtcMediaService(Dispatcher ui)
    {
        _ui = ui;
        _debounce = new DispatcherTimer(DispatcherPriority.Input, ui) { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await RefreshAsync(); };
        _recheck = new DispatcherTimer(DispatcherPriority.Background, ui);
        _recheck.Tick += async (_, _) => { _recheck.Stop(); await RefreshAsync(); };
        _poll = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = PollInterval };
        _poll.Tick += OnPollTick;
    }

    public async Task StartAsync()
    {
        if (_disposed) return;
        _poll.Start();
        await RequestManagerAsync();
        await RefreshAsync();
        Log.Info($"MusicIsland: SMTC started, {_routes.Count} session(s)");
    }

    async Task RequestManagerAsync()
    {
        if (_disposed || _manager is not null || _managerRequesting) return;
        _managerRequesting = true;
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed)
            {
                DetachManager(manager);
                return;
            }
            _manager = manager;
            manager.SessionsChanged += OnSessionsChanged;
            manager.CurrentSessionChanged += OnCurrentSessionChanged;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: requesting SMTC manager");
        }
        finally
        {
            _managerRequesting = false;
        }
    }

    void DetachManager(GlobalSystemMediaTransportControlsSessionManager? manager)
    {
        if (manager is null) return;
        try
        {
            manager.SessionsChanged -= OnSessionsChanged;
            manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: detaching SMTC manager");
        }
    }

    void DropManager()
    {
        DetachManager(_manager);
        _manager = null;
    }

    void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => Post(Schedule);
    void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => Post(Schedule);

    async void OnPollTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        try
        {
            if (_manager is null)
            {
                await RequestManagerAsync();
                if (_manager is null) return;
            }
            // Recovery/readback pass only. Normal discovery is event-driven.
            foreach (var state in _routes.Values)
            {
                state.MetadataRetries = 0;
                BeginMetadataRead(state);
            }
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: periodic SMTC refresh");
        }
    }

    void Schedule()
    {
        if (_disposed) return;
        // A burst is coalesced; the interval is not restarted on every event or progress would postpone it forever.
        if (!_debounce.IsEnabled) _debounce.Start();
    }

    void ScheduleRecheck(DateTimeOffset? due)
    {
        _recheck.Stop();
        if (_disposed || due is not { } at) return;
        double ms = (at - DateTimeOffset.UtcNow).TotalMilliseconds + 35;
        if (ms < 50) ms = 50;
        if (ms > int.MaxValue - 1) ms = int.MaxValue - 1;
        _recheck.Interval = TimeSpan.FromMilliseconds(ms);
        _recheck.Start();
    }

    static DateTimeOffset? Earliest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is { } x && b is { } y ? (x < y ? x : y) : a ?? b;

    void Post(Action action)
    {
        if (_disposed) return;
        void Run()
        {
            if (_disposed) return;
            try { action(); }
            catch (Exception ex) { Log.Error(ex, "MusicIsland: UI callback"); }
        }
        if (_ui.CheckAccess()) Run(); else _ui.BeginInvoke(new Action(Run));
    }

    void Subscribe(Session session)
    {
        session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
    }

    void Unsubscribe(Session session)
    {
        try
        {
            session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: unsubscribing from SMTC session");
        }
    }

    void OnMediaPropertiesChanged(Session sender, MediaPropertiesChangedEventArgs args) => Post(() =>
    {
        if (_routes.TryGetValue(sender, out var state))
        {
            state.MetadataRetries = 0;
            BeginMetadataRead(state);
            Schedule();
        }
    });

    void OnPlaybackInfoChanged(Session sender, PlaybackInfoChangedEventArgs args) => Post(Schedule);
    void OnTimelinePropertiesChanged(Session sender, TimelinePropertiesChangedEventArgs args) => Post(Schedule);

    async Task RefreshAsync()
    {
        if (_disposed) return;
        if (_reading)
        {
            _again = true;
            return;
        }
        _reading = true;
        try
        {
            do
            {
                _again = false;
                await RefreshCoreAsync();
            } while (_again && !_disposed);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: SMTC refresh");
        }
        finally
        {
            _reading = false;
        }
    }

    async Task RefreshCoreAsync()
    {
        if (_manager is null)
        {
            await RequestManagerAsync();
            if (_manager is null) return;
        }

        IReadOnlyList<Session> sessions;
        try { sessions = _manager.GetSessions(); }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: enumerating SMTC sessions");
            DropManager();
            await RequestManagerAsync();
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var live = new HashSet<Session>();
        foreach (var session in sessions)
        {
            live.Add(session);
            if (_routes.ContainsKey(session)) continue;
            string appId = SafeAppId(session);
            string? inheritedId = string.IsNullOrWhiteSpace(appId) ? null : _handover.Claim(appId, now);
            var state = new RouteState { Session = session, AppId = appId };
            if (inheritedId is not null && _departed.Remove(inheritedId, out var prior))
            {
                state.Id = prior.Id;
                state.Title = prior.Title; state.Artist = prior.Artist; state.Album = prior.Album;
                state.Track = prior.Track is { } old ? old with { Id = prior.Id } : null;
                state.Artwork = prior.Artwork;
                state.HasArtworkForTrack = prior.HasArtworkForTrack;
                state.ArtworkGuard = prior.ArtworkGuard;
                state.TrackChangedAt = prior.TrackChangedAt;
                state.ArtworkGeneration = prior.ArtworkGeneration;
                state.ArtworkHash = prior.ArtworkHash;
                state.ArtworkProvisional = prior.ArtworkProvisional;
                state.ArtworkWatchAt = prior.ArtworkWatchAt;
                state.ArtworkWatchIndex = prior.ArtworkWatchIndex;
            }
            else
            {
                state.Id = "smtc:" + Guid.NewGuid().ToString("N");
            }
            _routes[session] = state;
            try { Subscribe(session); }
            catch (Exception ex) { Log.Error(ex, "MusicIsland: subscribing to SMTC session"); }
            BeginMetadataRead(state);
        }

        foreach (var (session, state) in _routes.Where(pair => !live.Contains(pair.Key)).ToList())
        {
            Unsubscribe(session);
            _routes.Remove(session);
            if (state.Track is { Title.Length: > 0 })
            {
                _departed[state.Id] = state;
                _handover.Depart(state.Id, state.AppId, now);
            }
        }
        foreach (string id in _departed.Keys.Where(id => !_handover.Holds(id, now)).ToList())
            _departed.Remove(id);

        bool artworkRetryDue = _artworkRetryAt != default && now >= _artworkRetryAt;
        if (artworkRetryDue) _artworkRetryAt = default;

        foreach (var state in _routes.Values)
        {
            ReadStatus(state);
            if (artworkRetryDue && !state.HasArtworkForTrack && !state.ArtworkPending && state.Track?.Title.Length > 0)
                BeginMetadataRead(state);
            else if (state.ArtworkProvisional && !state.ArtworkPending && state.ArtworkWatchAt != DateTimeOffset.MinValue && now >= state.ArtworkWatchAt)
            {
                // The cover on screen may still be the previous song's: look again.
                state.ArtworkWatchAt = MediaArtworkGuard.NextWatch(state.TrackChangedAt, ref state.ArtworkWatchIndex) ?? DateTimeOffset.MinValue;
                BeginMetadataRead(state);
            }
        }

        var tracks = new List<MediaTrack>();
        foreach (var state in _routes.Values)
            if (state.Track is { Title.Length: > 0 } track) tracks.Add(track with { Id = state.Id });
        foreach (var departed in _departed.Values)
            if (departed.Track is { Title.Length: > 0 } track)
                tracks.Add(track with { Id = departed.Id, State = MediaPlaybackState.Paused });

        string? systemId = null;
        try
        {
            var system = _manager?.GetCurrentSession();
            if (system is not null && _routes.TryGetValue(system, out var selected)) systemId = selected.Id;
        }
        catch (Exception ex)
        {
            Log.Info($"MusicIsland: current session unavailable ({ex.GetType().Name})");
        }

        var decision = _stack.Update(tracks, now, systemId, Current?.Id);
        MediaTrack? next = tracks.FirstOrDefault(t => string.Equals(t.Id, decision.Current, StringComparison.Ordinal));
        BitmapSource? art = null;
        if (next is not null)
        {
            var liveState = _routes.Values.FirstOrDefault(s => s.Id == next.Id);
            art = liveState?.Artwork ?? (_departed.TryGetValue(next.Id, out var departed) ? departed.Artwork : null);
        }

        bool changed = !Equals(Current, next) || !ReferenceEquals(Artwork, art);
        if (changed)
        {
            Current = next;
            Artwork = art;
            LogCurrent(next);
            Changed?.Invoke();
        }

        DateTimeOffset? due = null;
        due = Earliest(due, decision.RecheckAt);
        due = Earliest(due, _handover.NextExpiry);
        foreach (var state in _routes.Values)
            if (state.ArtworkProvisional && state.ArtworkWatchAt != DateTimeOffset.MinValue) due = Earliest(due, state.ArtworkWatchAt);
        if (_artworkRetryAt != default) due = Earliest(due, _artworkRetryAt);
        ScheduleRecheck(due);
    }

    void LogCurrent(MediaTrack? track)
    {
        if (track is null)
        {
            if (_loggedKey.Length > 0) Log.Info("MusicIsland: no current media");
            _loggedKey = "";
            return;
        }
        string key = track.Id + "\u001f" + track.Identity + "\u001f" + track.State;
        if (key == _loggedKey) return;
        _loggedKey = key;
        Log.Info($"MusicIsland: current app='{track.SourceAppId}' title='{track.Title}' artist='{track.Artist}' state={track.State} timeline={track.HasTimeline} controls=toggle:{track.CanToggle}/prev:{track.CanPrevious}/next:{track.CanNext}/seek:{track.CanSeek}");
    }

    void ReadStatus(RouteState state)
    {
        try
        {
            var info = state.Session.GetPlaybackInfo();
            var timeline = state.Session.GetTimelineProperties();
            var status = info.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => MediaPlaybackState.Paused,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => MediaPlaybackState.Stopped,
                _ => MediaPlaybackState.Unknown,
            };
            bool known = timeline.EndTime > timeline.StartTime && timeline.LastUpdatedTime.Year > 2001
                && timeline.Position >= timeline.StartTime && timeline.Position <= timeline.EndTime;
            var controls = info.Controls;
            var old = state.Track ?? new MediaTrack { Id = state.Id, SourceAppId = state.AppId };
            double rate = info.PlaybackRate ?? 1;
            state.Track = old with
            {
                Id = state.Id,
                SourceAppId = state.AppId,
                Title = state.Title,
                Artist = state.Artist,
                Album = state.Album,
                State = status,
                TimelineKnown = known,
                TimelineStart = known ? timeline.StartTime : TimeSpan.Zero,
                Duration = known ? timeline.EndTime - timeline.StartTime : TimeSpan.Zero,
                ReportedPosition = known ? timeline.Position - timeline.StartTime : TimeSpan.Zero,
                PositionAt = timeline.LastUpdatedTime,
                PlaybackRate = double.IsFinite(rate) && rate > 0 ? rate : 1,
                CanToggle = controls.IsPlayPauseToggleEnabled || (status == MediaPlaybackState.Playing ? controls.IsPauseEnabled : controls.IsPlayEnabled),
                CanPrevious = controls.IsPreviousEnabled,
                CanNext = controls.IsNextEnabled,
                CanSeek = known && controls.IsPlaybackPositionEnabled,
            };
        }
        catch (Exception ex)
        {
            Log.Info($"MusicIsland: session state unavailable for '{state.AppId}' ({ex.GetType().Name})");
            if (state.Track is not null)
                state.Track = state.Track with
                {
                    State = MediaPlaybackState.Unknown, TimelineKnown = false,
                    CanToggle = false, CanPrevious = false, CanNext = false, CanSeek = false,
                };
        }
    }

    void BeginMetadataRead(RouteState state)
    {
        if (_disposed) return;
        state.MetadataRevision++;
        _ = ReadMetadataAsync(state, state.MetadataRevision);
    }

    async Task ReadMetadataAsync(RouteState state, int revision)
    {
        try
        {
            var props = await state.Session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(MetadataTimeout);
            if (_disposed || revision != state.MetadataRevision || !IsLive(state)) return;
            string title = (props.Title ?? "").Trim();
            string artist = (string.IsNullOrWhiteSpace(props.Artist) ? props.AlbumArtist ?? "" : props.Artist).Trim();
            string album = (props.AlbumTitle ?? "").Trim();
            if (title.Length == 0 && state.Title.Length == 0)
            {
                RetryMetadata(state, "empty title");
                return;
            }
            if (title.Length == 0) return; // transient loading/empty report: keep the last known song

            state.MetadataRetries = 0;
            var now = DateTimeOffset.UtcNow;
            var old = state.Track;
            bool first = old is null || old.Title.Length == 0;
            bool newSong = old is { Title.Length: > 0 }
                && (!string.Equals(old.Title, title, StringComparison.OrdinalIgnoreCase)
                    || old.Artist.Length > 0 && artist.Length > 0 && !string.Equals(old.Artist, artist, StringComparison.OrdinalIgnoreCase));
            state.Title = title;
            state.Artist = artist;
            state.Album = album;
            if (old is null)
            {
                state.Track = new MediaTrack { Id = state.Id, SourceAppId = state.AppId, Title = title, Artist = artist, Album = album };
            }
            else if (newSong)
            {
                state.Track = old with
                {
                    Title = title, Artist = artist, Album = album,
                    TimelineKnown = false, Duration = TimeSpan.Zero, ReportedPosition = TimeSpan.Zero, TimelineStart = TimeSpan.Zero,
                };
            }
            else
            {
                state.Track = old with { Title = title, Artist = artist, Album = album };
            }
            if (first || newSong)
            {
                state.TrackChangedAt = now;
                state.ArtworkGuard.NewTrack(now);
                state.ArtworkRetried = false;
                if (newSong)
                {
                    state.ArtworkGeneration++;
                    state.Artwork = null;
                    state.HasArtworkForTrack = false;
                    state.ArtworkPending = false;
                    state.ArtworkProvisional = false;
                    state.ArtworkHash = null;
                    state.ArtworkWatchAt = DateTimeOffset.MinValue;
                    state.ArtworkWatchIndex = 0;
                }
            }
            // A provisional cover keeps being re-read: the player may swap in the real one at any time.
            if (props.Thumbnail is { } thumbnail && (!state.HasArtworkForTrack || state.ArtworkProvisional) && !state.ArtworkPending)
                BeginArtworkRead(state, thumbnail);
            Schedule();
        }
        catch (Exception ex)
        {
            if (_disposed || revision != state.MetadataRevision) return;
            if (ex is TimeoutException) RetryMetadata(state, "timeout");
            else Log.Info($"MusicIsland: metadata read failed for '{state.AppId}' ({ex.GetType().Name})");
            if (IsLive(state)) Schedule();
        }
    }

    void RetryMetadata(RouteState state, string why)
    {
        if (state.MetadataRetries >= MetadataRetryDelaysMs.Length) return;
        // Empty-title background sessions are common (and some players leave stale sessions behind).
        // Retry quietly with backoff; only a real title ever reaches the log or the island.
        int delay = MetadataRetryDelaysMs[state.MetadataRetries++];
        _ = RetryMetadataAfterAsync(state, state.MetadataRevision, delay);
    }

    async Task RetryMetadataAfterAsync(RouteState state, int revision, int delay)
    {
        await Task.Delay(delay);
        Post(() =>
        {
            if (_disposed || !IsLive(state) || revision != state.MetadataRevision) return;
            BeginMetadataRead(state);
        });
    }

    void BeginArtworkRead(RouteState state, IRandomAccessStreamReference thumbnail)
    {
        state.ArtworkPending = true;
        int generation = ++state.ArtworkGeneration;
        _ = ReadArtworkAsync(state, thumbnail, generation);
    }

    async Task ReadArtworkAsync(RouteState state, IRandomAccessStreamReference thumbnail, int generation)
    {
        try
        {
            using var stream = await thumbnail.OpenReadAsync().AsTask().WaitAsync(ArtworkTimeout);
            if (stream.Size == 0 || stream.Size > MaxArtworkBytes) { state.ArtworkPending = false; return; }
            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size).AsTask().WaitAsync(ArtworkTimeout);
            var bytes = new byte[(int)stream.Size];
            reader.ReadBytes(bytes);
            ulong hash = BitConverter.ToUInt64(SHA256.HashData(bytes), 0);
            var now = DateTimeOffset.UtcNow;
            if (_disposed || generation != state.ArtworkGeneration || !IsLive(state)) return;
            if (state.HasArtworkForTrack && hash == state.ArtworkHash)
            {
                // Still the image already on screen: no decode, no swap, no flicker.
                state.ArtworkPending = false;
                if (state.ArtworkProvisional && state.ArtworkWatchAt == DateTimeOffset.MinValue)
                    state.ArtworkProvisional = false;   // the settle window is over and nothing changed
                return;
            }
            var decision = state.ArtworkGuard.Evaluate(hash, state.AppId, state.Album, now);
            if (decision == MediaArtworkDecision.RetryLater)
            {
                state.ArtworkPending = false;
                if (!state.ArtworkRetried)
                {
                    state.ArtworkRetried = true;
                    _artworkRetryAt = state.TrackChangedAt + MediaArtworkGuard.Hold + TimeSpan.FromMilliseconds(50);
                    ScheduleRecheck(_artworkRetryAt);
                }
                Log.Info($"MusicIsland: held back stale thumbnail app='{state.AppId}' album='{state.Album}'");
                return;
            }
            var bitmap = await Task.Run(() => DecodeArtwork(bytes));
            if (_disposed || generation != state.ArtworkGeneration || !IsLive(state)) return;
            state.Artwork = bitmap;
            state.HasArtworkForTrack = bitmap is not null;
            state.ArtworkHash = bitmap is null ? (ulong?)null : hash;
            state.ArtworkPending = false;
            state.ArtworkGuard.Accepted(hash, state.AppId, state.Album);
            // While a track change is settling, any image may still be replaced by the track's real
            // cover (Kugou reports a transitional one first, then swaps it a few hundred ms later).
            bool wasProvisional = state.ArtworkProvisional;
            bool keepLooking = bitmap is not null
                && (decision == MediaArtworkDecision.AcceptProvisional || now - state.TrackChangedAt < MediaArtworkGuard.Settle);
            state.ArtworkWatchIndex = 0;
            DateTimeOffset? nextWatch = null;
            while (keepLooking)
            {
                var candidate = MediaArtworkGuard.NextWatch(state.TrackChangedAt, ref state.ArtworkWatchIndex);
                if (candidate is null) break;
                if (candidate > now) { nextWatch = candidate; break; }
            }
            state.ArtworkProvisional = nextWatch is not null;
            state.ArtworkWatchAt = nextWatch ?? DateTimeOffset.MinValue;
            if (state.ArtworkProvisional) Log.Info($"MusicIsland: provisional cover (may still be replaced) app='{state.AppId}'");
            else if (wasProvisional) Log.Info($"MusicIsland: cover settled app='{state.AppId}'");
            Post(Schedule);
        }
        catch (Exception ex)
        {
            state.ArtworkPending = false;
            if (!_disposed && IsLive(state)) Log.Info($"MusicIsland: artwork unavailable for '{state.AppId}' ({ex.GetType().Name})");
        }
    }

    static BitmapSource? DecodeArtwork(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 128;
            image.StreamSource = input;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Log.Info($"MusicIsland: artwork decode failed ({ex.GetType().Name})");
            return null;
        }
    }

    bool IsLive(RouteState state) => _routes.TryGetValue(state.Session, out var current) && ReferenceEquals(current, state);

    static string SafeAppId(Session session)
    {
        try { return session.SourceAppUserModelId ?? ""; }
        catch { return ""; }
    }

    RouteState? StateFor(MediaTrack? track) =>
        track is null ? null : _routes.Values.FirstOrDefault(s => string.Equals(s.Id, track.Id, StringComparison.Ordinal));

    public async Task TogglePlayPauseAsync()
    {
        var track = Current;
        var state = StateFor(track);
        if (track is null || state is null || !track.CanToggle) return;
        await SendAsync(state, s => s.TryTogglePlayPauseAsync(), "toggle");
    }

    public async Task PreviousAsync()
    {
        var track = Current;
        var state = StateFor(track);
        if (track is null || state is null || !track.CanPrevious) return;
        await SendAsync(state, s => s.TrySkipPreviousAsync(), "previous");
    }

    public async Task NextAsync()
    {
        var track = Current;
        var state = StateFor(track);
        if (track is null || state is null || !track.CanNext) return;
        await SendAsync(state, s => s.TrySkipNextAsync(), "next");
    }

    public async Task SeekAsync(double fraction)
    {
        var track = Current;
        var state = StateFor(track);
        if (track is null || state is null || !track.CanSeek || !track.HasTimeline) return;
        if (track.SeekPositionTicks(fraction) is not { } ticks) return;
        try
        {
            if (await state.Session.TryChangePlaybackPositionAsync(ticks))
            {
                Log.Info($"MusicIsland: seek -> {TimeSpan.FromTicks(ticks).TotalSeconds:0.0}s");
                await RefreshAfterCommandAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: seeking");
        }
    }

    async Task SendAsync(RouteState state, Func<Session, IAsyncOperation<bool>> send, string name)
    {
        try
        {
            bool ok = await send(state.Session);
            Log.Info($"MusicIsland: command {name} -> {(ok ? "ok" : "refused")}");
            if (ok) await RefreshAfterCommandAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MusicIsland: sending " + name);
        }
    }

    async Task RefreshAfterCommandAsync()
    {
        // Players acknowledge a command before their state events settle; read back twice.
        foreach (int delay in new[] { 140, 420 })
        {
            await Task.Delay(delay);
            Post(Schedule);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounce.Stop();
        _recheck.Stop();
        _poll.Stop();
        DropManager();
        foreach (var state in _routes.Values) Unsubscribe(state.Session);
        _routes.Clear();
        _departed.Clear();
        Current = null;
        Artwork = null;
    }
}

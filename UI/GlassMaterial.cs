using System.Buffers;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MacDock.Core;
using MacDock.Interop;
using static MacDock.Interop.NativeMethods;

namespace MacDock.UI;

/// <summary>
/// 玻璃的"液态"副本（2026-12-19 用户定案：只保留这一层，动态也用它）。没有系统模糊垫底了：Dock 板和灵动岛的整块
/// 玻璃就是这里按帧交出来的一张"玻璃底下那一块"的像素（<see cref="LiquidGlass"/>：很轻的模糊 + 边缘折射），
/// 由墨水层画出来，着色、描边、阴影仍归 <see cref="GlassStyle"/>，叠在这张副本上面。
///
/// 怎么跟上背后：
/// <list type="bullet">
/// <item><b>静止时</b>不做排他截屏：每 200ms 用**普通截屏**（不排他、什么都不碰）探一次板外那一圈
///   （<see cref="LiquidGlass.ChangeScore"/>：按 16px 块取最动静的一块，细动条也不会被平均掉）；
///   <see cref="BackdropWatch"/> 的窗口事件（切前台/开关/最小化/拖动）来了就立刻开始动。</item>
/// <item><b>背后在动</b>：连着用排他截屏（<see cref="BackdropSample"/>：那一两帧里本进程窗口从录屏/截屏里消失）
///   一帧一帧地截，逐帧比较前后两张（都剔了自家窗口，整块区域都能比），有新画面就重画副本推上去；
///   连续两次一样才算静止、回到低频探测。每次截的是板 + <see cref="DefaultMarginPx"/> 的一圈，
///   两张之间只要有变化就一直截，所以没有"从磨砂切回清晰"的淡入淡出，只有副本在跟着变。</item>
/// <item>本进程自己的像素变了（Dock 放大/滑动/标签、灵动岛移动或换内容）：调用方每帧调 <see cref="NoteOwnChange"/>，
///   之后的探测只用来对基线、不参与"背后动了"的判断；另一块玻璃面（让位到 Dock 下面的灵动岛）从比较里挖掉。</item>
/// </list>
/// 板来回滑动/形变不重截：副本的截取区域是围着板留了一圈余量的（板动时只从同一份原始像素里按新位置重画轮廓），
/// 真跑出区域才换区域重截。首次出现淡入 120ms；之后换副本直接替换（背后在动时每一帧都是新画面）。
///
/// 状态全在 UI 线程上；后台线程只做截屏和模糊，结果带代号回来，期间板藏了/换了代就丢掉。
/// </summary>
internal sealed class GlassMaterial
{
    /// <summary>截取区域比板每边多留的宽度（物理像素）：模糊取样、折射带，以及板滑动/呼吸/展开时的余量。</summary>
    public const int DefaultMarginPx = 24;
    const int IdleProbeMs = 200;
    const int MotionIntervalMs = 16;
    /// <summary>连续两次排他截屏一模一样才算静止。</summary>
    const int CalmFrames = 2;
    const int FadeStepMs = 24, FadeInMs = 120;

    static readonly List<GlassMaterial> All = new();
    static int _ownVersion;

    /// <summary>本进程有窗口刚重画过、可能压在玻璃附近：所有玻璃的下一次探测只对基线，不参与"背后动了"的判定。</summary>
    public static void NoteOwnChange() => Interlocked.Increment(ref _ownVersion);

    /// <summary>窗口事件（切前台 / 开关 / 最小化 / 被拖动）说玻璃背后可能有东西在变：所有在用的玻璃马上开始截。</summary>
    public static void RefreshAll()
    {
        foreach (var material in All) material.Nudge();
    }

    readonly string _name;
    readonly int _margin;
    readonly Action<double, double, double> _onMean;
    readonly Action _changed;
    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer _timer, _fadeTimer;
    readonly ProbeState _probe = new();

    bool _active;
    int _generation;
    bool _busy, _moving, _needCapture, _firstCopy;
    int _calm, _ownSeen, _failures;
    long _fadeAt = -1;

    /// <summary>板此刻在屏幕上的矩形（物理像素；收起时可能是负坐标，不裁 —— 位图尺寸保持不变）与圆角半径。</summary>
    RECT _plate;
    int _radius;
    /// <summary>当前副本的截取区域（已裁到显示器内）。</summary>
    RECT _region;
    int _bytes;

    // 当前副本：截取区域上的原始像素、轻模糊、边缘用的更清晰的一份、以及重画轮廓时的临时画布。都是 ArrayPool 租的。
    byte[]? _raw, _soft, _rim, _pixels;

    // 位图复用：WriteableBitmap 容量只增不减（板尺寸每次变化只写左上 pw×ph 的有效区），
    // 对外交出覆盖有效区的 CroppedBitmap 视图（尺寸没变时复用同一个对象）。
    WriteableBitmap? _capacity;
    BitmapSource? _cropped;
    int _cropW, _cropH;

    /// <summary>画在墨水层最底下的那一层：盖住 <see cref="BitmapRect"/>（屏幕像素），按 <see cref="Opacity"/> 混合。</summary>
    public BitmapSource? Bitmap { get; private set; }
    public RECT BitmapRect { get; private set; }
    public double Opacity { get; private set; }

    public GlassMaterial(string name, Action<double, double, double> onMean, Action changed, int marginPx = DefaultMarginPx)
    {
        _name = name;
        _margin = marginPx;
        _onMean = onMean;
        _changed = changed;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(IdleProbeMs) };
        _timer.Tick += (_, _) => Pump();
        _fadeTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(FadeStepMs) };
        _fadeTimer.Tick += (_, _) => Step();
        lock (All) All.Add(this);
    }

    /// <summary>板出来了：开始跟。重复调用没事。</summary>
    public void Activate()
    {
        if (_active) return;
        _active = true;
        _moving = false;
        _needCapture = true;
        _calm = _failures = 0;
        _firstCopy = true;
        _probe.Reset();
        Opacity = 0;
        _fadeTimer.Stop();
        Schedule();
        Pump();
    }

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _generation++;
        _timer.Stop();
        _fadeTimer.Stop();
        _moving = _needCapture = _firstCopy = false;
        _calm = _failures = 0;
        Opacity = 0;
        DropCopy();
        _changed();
    }

    /// <summary>板此刻在屏幕上的矩形（物理像素，可以是滑动/形变中的位置）：拿现有副本按新位置重画；盖不住才换区域重截。</summary>
    public void SetShape(RECT platePx, int radiusPx)
    {
        if (platePx.Equals(_plate) && radiusPx == _radius) return;
        _plate = platePx;
        _radius = radiusPx;
        if (!_active || platePx.Width <= 0 || platePx.Height <= 0) return;
        if (Render()) return;
        _moving = true;
        _calm = 0;
        _needCapture = true;
        if (!_busy) Pump();
    }

    void Nudge()
    {
        if (!_active) return;
        _moving = true;
        _calm = 0;
        _needCapture = true;
        if (!_busy) Pump();
    }

    void Schedule()
    {
        if (!_active) return;
        int ms = _failures > 0
            ? Math.Min(60 * (1 << Math.Min(_failures, 5)), 2000)
            : _moving || _needCapture ? MotionIntervalMs : IdleProbeMs;
        _timer.Interval = TimeSpan.FromMilliseconds(ms);
        if (!_timer.IsEnabled) _timer.Start();
    }

    /// <summary>定时器每拍一次（以及被事件叫醒时）：该截就截，该探就探。上一枪还没回来就等下一拍。</summary>
    void Pump()
    {
        if (!_active || _busy) return;
        if (_plate.Width <= 0 || _plate.Height <= 0) { Schedule(); return; }
        int own = Volatile.Read(ref _ownVersion);
        bool resync = own != _ownSeen;
        _ownSeen = own;
        if (_moving || _needCapture)
        {
            _needCapture = false;
            StartCapture();
        }
        else StartProbe(resync);
    }

    void StartCapture()
    {
        if (!ActiveRegion(out var region)) { Schedule(); return; }
        int w = region.Width, h = region.Height;
        int bytes = checked(w * h * 4);
        _busy = true;
        int gen = _generation;
        Task.Run(() =>
        {
            byte[]? raw = null, soft = null, rim = null, scratch = null;
            bool ok = false;
            try
            {
                var pool = ArrayPool<byte>.Shared;
                raw = pool.Rent(bytes);
                soft = pool.Rent(bytes);
                rim = pool.Rent(bytes);
                scratch = pool.Rent(bytes);
                if (BackdropSample.CapturePixels(region, true, raw))
                {
                    var source = raw.AsSpan(0, bytes);
                    LiquidGlass.Blur(source, soft.AsSpan(0, bytes), scratch.AsSpan(0, bytes), w, h, LiquidGlass.BlurRadiusPx);
                    LiquidGlass.Blur(source, rim.AsSpan(0, bytes), scratch.AsSpan(0, bytes), w, h, LiquidGlass.RimBlurRadiusPx);
                    ok = true;
                }
            }
            catch (Exception ex) { Log.Error(ex, $"{_name}: capturing the backdrop"); }
            finally
            {
                if (!ok) { Return(raw); Return(soft); Return(rim); raw = soft = rim = null; }
                if (scratch is not null) ArrayPool<byte>.Shared.Return(scratch);
                _dispatcher.BeginInvoke(DispatcherPriority.Render, () => Captured(gen, ok, region, w, h, raw, soft, rim));
            }
        });
    }

    void Captured(int gen, bool ok, RECT region, int w, int h, byte[]? raw, byte[]? soft, byte[]? rim)
    {
        _busy = false;
        if (gen != _generation || !_active)
        {
            Return(raw); Return(soft); Return(rim);
            Schedule();
            return;
        }
        if (!ok)
        {
            _failures++;
            _needCapture = true;
            Schedule();
            return;
        }
        _failures = 0;
        int bytes = w * h * 4;
        double score = double.NaN;
        if (_raw is not null && _bytes == bytes && _region.Equals(region))
            score = LiquidGlass.ChangeScore(_raw, raw, w, h, default, ReadOnlySpan<RECT>.Empty);
        Return(_raw); Return(_soft); Return(_rim);
        _raw = raw; _soft = soft; _rim = rim;
        _region = region; _bytes = bytes;
        var mean = LiquidGlass.Mean(_raw!, w, h, new RECT(_plate.Left - region.Left, _plate.Top - region.Top, _plate.Right - region.Left, _plate.Bottom - region.Top));
        _onMean(mean.R, mean.G, mean.B);
        if (_firstCopy)
        {
            _firstCopy = false;
            Opacity = 0;
            _fadeAt = -1;
            if (!_fadeTimer.IsEnabled) _fadeTimer.Start();
        }
        if (!Render()) { _needCapture = true; _moving = true; }
        if (!double.IsNaN(score) && !LiquidGlass.IsMoving(score))
        {
            if (++_calm >= CalmFrames && _moving)
            {
                _moving = false;
                _calm = 0;
                _probe.Reset();   // 探测的基线是动之前的，回去之后第一枪只重新对基线
            }
        }
        else _calm = 0;
        Schedule();
    }

    void StartProbe(bool resync)
    {
        if (!ActiveRegion(out var region)) { Schedule(); return; }
        RECT plate = _plate;
        RECT[] masks = OtherPlates(region);
        _busy = true;
        int gen = _generation;
        Task.Run(() =>
        {
            double score = 0;
            bool ok = false;
            try { (score, ok) = _probe.Compare(region, plate, masks, resync); }
            catch (Exception ex) { Log.Error(ex, $"{_name}: probing the backdrop"); }
            _dispatcher.BeginInvoke(DispatcherPriority.Background, () => Probed(gen, score, ok));
        });
    }

    void Probed(int gen, double score, bool ok)
    {
        _busy = false;
        if (gen != _generation || !_active) { Schedule(); return; }
        if (ok && LiquidGlass.IsMoving(score))
        {
            _moving = true;
            _calm = 0;
            _needCapture = true;
            Pump();
            return;
        }
        Schedule();
    }

    /// <summary>截取/探测用的区域：现有副本的原始像素盖得住板就用现有的（区域稳定、不重复分配），否则围着板的可见部分重新划。</summary>
    bool ActiveRegion(out RECT region)
    {
        var monitor = MonitorOf(_plate);
        var vis = Intersect(_plate, monitor);
        if (vis.Width <= 0 || vis.Height <= 0) { region = default; return false; }
        if (_raw is not null && _region.Width > 0 && Covered(_plate, _region, monitor)) { region = _region; return true; }
        region = Intersect(new RECT(vis.Left - _margin, vis.Top - _margin, vis.Right + _margin, vis.Bottom + _margin), monitor);
        return region.Width > 0 && region.Height > 0;
    }

    /// <summary>用现有原始像素按板此刻的矩形重画。没有副本、或板露出的部分盖不住时返回 false。</summary>
    bool Render()
    {
        if (_raw is null || _soft is null || _rim is null || _plate.Width <= 0 || _plate.Height <= 0) return false;
        var monitor = MonitorOf(_plate);
        var vis = Intersect(_plate, monitor);
        if (vis.Width <= 0 || vis.Height <= 0) return true;   // 整块在屏幕外：没有要画的东西
        if (_region.Width <= 0 || !Covered(_plate, _region, monitor)) return false;
        int pw = _plate.Width, ph = _plate.Height;
        int bytes = checked(pw * ph * 4);
        if (_pixels is null || _pixels.Length < bytes) { Return(_pixels); _pixels = ArrayPool<byte>.Shared.Rent(bytes); }
        LiquidGlass.Render(_soft.AsSpan(0, _bytes), _rim.AsSpan(0, _bytes), _region.Width, _region.Height,
            _plate.Left - _region.Left, _plate.Top - _region.Top, pw, ph, _radius, _pixels.AsSpan(0, bytes));
        if (_capacity is null || _capacity.PixelWidth < pw || _capacity.PixelHeight < ph)
        {
            _capacity = new WriteableBitmap(Math.Max(pw, _capacity?.PixelWidth ?? 0), Math.Max(ph, _capacity?.PixelHeight ?? 0),
                96, 96, PixelFormats.Bgra32, null);
            _cropped = null;
        }
        _capacity.WritePixels(new Int32Rect(0, 0, pw, ph), _pixels, pw * 4, 0);
        if (_cropped is null || _cropW != pw || _cropH != ph)
        {
            _cropW = pw; _cropH = ph;
            _cropped = pw == _capacity.PixelWidth && ph == _capacity.PixelHeight
                ? _capacity
                : new CroppedBitmap(_capacity, new Int32Rect(0, 0, pw, ph));
        }
        Bitmap = _cropped;
        BitmapRect = _plate;
        _changed();
        return true;
    }

    /// <summary>首次出现时快速淡入（120ms），之后换副本都是直接替换。</summary>
    void Step()
    {
        long now = Environment.TickCount64;
        double dt = _fadeAt < 0 ? FadeStepMs : Math.Min(now - _fadeAt, 100);
        _fadeAt = now;
        double next = Math.Min(1, Opacity + dt / FadeInMs);
        if (next != Opacity) { Opacity = next; _changed(); }
        if (next >= 1) { _fadeTimer.Stop(); _fadeAt = -1; }
    }

    void DropCopy()
    {
        Return(_raw); Return(_soft); Return(_rim); Return(_pixels);
        _raw = _soft = _rim = _pixels = null;
        _region = default;
        _bytes = 0;
        Bitmap = null;
        _capacity = null;
        _cropped = null;
        _cropW = _cropH = 0;
        BitmapRect = default;
    }

    static void Return(byte[]? array)
    {
        if (array is not null) ArrayPool<byte>.Shared.Return(array);
    }

    static RECT Intersect(RECT a, RECT b) =>
        new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    /// <summary>板露在显示器里的那一块是不是整个落在 <paramref name="region"/> 里（板在屏幕外的部分不用管）。</summary>
    static bool Covered(RECT plate, RECT region, RECT monitor)
    {
        var vis = Intersect(plate, monitor);
        if (vis.Width <= 0 || vis.Height <= 0) return true;
        return region.Width > 0 && region.Height > 0
            && vis.Left >= region.Left && vis.Top >= region.Top && vis.Right <= region.Right && vis.Bottom <= region.Bottom;
    }

    /// <summary>板所在的显示器（整块，含任务栏）：屏幕坐标一律按它裁。</summary>
    static RECT MonitorOf(RECT r)
    {
        var centre = new POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(MonitorFromPoint(centre, 2 /* MONITOR_DEFAULTTONEAREST */), ref info) ? info.rcMonitor : r;
    }

    /// <summary>别的玻璃面此刻在屏幕上的矩形（相对本块的截取区域，外扩一圈把贴身阴影和间隙也挖掉）。</summary>
    RECT[] OtherPlates(RECT region)
    {
        List<RECT>? masks = null;
        foreach (var other in All)
        {
            if (other == this || !other._active || other._plate.Width <= 0 || other._plate.Height <= 0) continue;
            var m = new RECT(other._plate.Left - 12, other._plate.Top - 12, other._plate.Right + 12, other._plate.Bottom + 12);
            (masks ??= new()).Add(new RECT(m.Left - region.Left, m.Top - region.Top, m.Right - region.Left, m.Bottom - region.Top));
        }
        return masks is null ? [] : [.. masks];
    }

    /// <summary>两张探测截屏轮流当基线；只在后台线程上用（同一时刻只有一枪）。</summary>
    sealed class ProbeState
    {
        byte[]? _last, _now;
        RECT _region;

        public void Reset() { _last = null; _region = default; }

        /// <summary>截一张和上一张比，返回（变化量, 是否截成功）；<paramref name="resync"/> 为 true（或区域换了）只记基线、返回 0。</summary>
        public (double Score, bool Ok) Compare(RECT region, RECT plate, RECT[] masks, bool resync)
        {
            int bytes = region.Width * region.Height * 4;
            if (bytes <= 0) { _last = null; return (0, false); }
            bool fresh = resync || _last is null || !_region.Equals(region) || _last.Length < bytes;
            _region = region;
            if (_now is null || _now.Length < bytes) { _now = new byte[bytes]; fresh = true; }
            if (!BackdropSample.CapturePixels(region, false, _now)) return (0, false);
            double score = 0;
            if (!fresh)
            {
                var local = new RECT(plate.Left - region.Left, plate.Top - region.Top, plate.Right - region.Left, plate.Bottom - region.Top);
                score = LiquidGlass.ChangeScore(_last!, _now, region.Width, region.Height, local, masks);
            }
            (_last, _now) = (_now, _last);
            return (score, true);
        }
    }
}

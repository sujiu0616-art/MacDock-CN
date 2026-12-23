namespace MacDock.Core;

/// <summary>
/// Dock geometry in "dock space": <c>u</c> runs along the dock, <c>v</c> is the distance from the
/// screen edge. Everything is in device-independent pixels and derived from the icon size, so the
/// proportions stay the same at every size, like the macOS Dock.
/// </summary>
internal sealed class DockMetrics(double iconSize, double maxSize, double? edgeGapOverride = null)
{
    public double IconSize { get; } = iconSize;
    public double MaxSize { get; } = maxSize;
    public double? EdgeGapOverride { get; } = edgeGapOverride;

    /// <summary>Gap between the screen edge and the dock plate.</summary>
    public double EdgeGap => EdgeGapOverride is double gap and >= 0 ? gap : Math.Round(IconSize * 0.09);
    /// <summary>Plate padding around the icons.</summary>
    /// <summary>
    /// 玻璃板上下（垂直于 Dock 走向的两侧）的内边距。
    /// 0.28 × 32 ≈ 9 → 板高 50，图标/板高 = 0.64，和 macOS Dock 一致（48/76 ≈ 0.63）。
    /// 板子太薄时，连续圆角的过渡段塞不进半个板高，曲线只能在起弯处留一个曲率跳变
    /// （板高 44、半径 21 时起点曲率已经是 1/r 的 47%，肉眼就是"忽然起弯"）。
    /// </summary>
    public double Pad => Math.Round(IconSize * 0.16);   // 38 DIU icons → 6 DIU padding → 50 DIU plate

    /// <summary>
    /// 玻璃板左右两端的内边距。比上下（<see cref="Pad"/>）宽得多 ——
    /// 原来左右用的是同一个 2px，第一个/最后一个图标几乎贴着玻璃边缘，很局促。
    /// </summary>
    public double SidePad => Math.Round(IconSize * 0.26);   // 板高 = 图标 + 2*Pad ≈ 1.56×（macOS 约 1.58×）
    /// <summary>Space between two resting icons.</summary>
    public double Gap => IconSize * 0.17;   // 图标之间的间距（0.075 -> 0.105 -> 0.135 -> 0.17）
    /// <summary>Width of the separator slot between pinned and running apps (the line sits in its middle).</summary>
    public double SeparatorWidth => Math.Round(IconSize * 0.28);
    /// <summary>How far from the pointer icons are still magnified.</summary>
    public double Range => IconSize * 2.6;
    public double PlateThickness => IconSize + 2 * Pad;
    /// <summary>
    /// Corner radius of the plate: a share of its height (the Dock grows rounder with bigger icons),
    /// within the range macOS stays in so the plate never looks like a pill or a rectangle.
    /// </summary>
    // 连续圆角在**相同半径**下比圆弧看着更方（曲率被摊到更长的过渡段上），所以半径要给得比
    // 圆弧版本更大才等效。0.30 那档是圆弧时代的比例，换成 Apple 曲线后就明显偏方。
    // 0.32 × 50 = 16：正好卡在 half/K = 16.35 —— 过渡段没吃满半个板高，顶部还留半像素直边，
    // 曲线是完整 squircle（u≈1，曲率从 0 起）；再往上就开始压缩、端头往胶囊走（0.38 用户嫌大）。
    public double PlateRadius => Math.Clamp(PlateThickness * 0.32, 12, 30);
    public double DotSize => Math.Max(3, Math.Round(IconSize * 0.085));
    /// <summary>Highest an icon can reach: magnified, or resting and bouncing.</summary>
    public double TallestIcon => Math.Max(MaxSize, IconSize * 1.7);
    /// <summary>Room for the name label beyond the tallest icon.</summary>
    public double LabelRoom => 44 + IconSize * 1.6; // also room to drag an icon out of the dock
    public double WindowThickness => EdgeGap + Pad + TallestIcon + LabelRoom;
}

/// <summary>One entry of the strip: an icon (magnifies) or a separator (fixed width).</summary>
internal readonly record struct DockSlot(bool IsIcon, double Presence, bool Fixed = false);

internal sealed class DockLayout
{
    double[] _restStarts = [], _restSlots = [], _magSlots = [];
    double _fixedLeft = double.PositiveInfinity, _fixedRight = double.NegativeInfinity;

    /// <summary>指针是否落在固定项（Start）的静止区间内（含左侧板边留白）；用静止几何，不受放大动画影响。</summary>
    public bool OverFixed(double u) => _fixedRight >= _fixedLeft && u >= _fixedLeft && u <= _fixedRight;

    /// <summary>Start of each entry along the dock.</summary>
    public double[] Starts { get; private set; } = [];
    /// <summary>Drawn size of each entry (icons are square; separators use it as their width).</summary>
    public double[] Sizes { get; private set; } = [];
    public double PlateStart { get; private set; }
    public double PlateEnd { get; private set; }
    public double RestPlateStart { get; private set; }
    public double RestPlateEnd { get; private set; }

    /// <param name="length">Length of the dock window along the edge.</param>
    /// <param name="pointer">Pointer position along the dock, or null when it has never been over it.</param>
    /// <param name="amount">0 = at rest, 1 = fully magnified (animated on enter / leave).</param>
    /// <summary>通知呼吸的放大幅度：1.0 → 1.10 → 1.0（设计规范里的 attention pulse 量级）。</summary>
    const double BreatheScale = 0.18;

    public void Compute(DockMetrics m, IReadOnlyList<DockSlot> slots, double length, double? pointer, double amount, double uniform = 1, double rangeScale = 1,
        int breatheIndex = -1, double amount2 = 0, double rangeScale2 = 1)
    {
        int n = slots.Count;
        if (Starts.Length != n)
        {
            Starts = new double[n];
            Sizes = new double[n];
            _restStarts = new double[n];
            _restSlots = new double[n];
            _magSlots = new double[n];
        }

        // Each entry owns its trailing gap and shrinks with it while it appears / disappears,
        // so the total is simply the sum minus the one gap after the last entry.
        double s = m.IconSize, g = m.Gap;
        double restTotal = 0;
        for (int i = 0; i < n; i++)
        {
            double width = slots[i].IsIcon ? s : m.SeparatorWidth;
            _restSlots[i] = (width + g) * slots[i].Presence;
            restTotal += _restSlots[i];
        }
        double restLength = Math.Max(s, restTotal - g);
        double restStart = (length - restLength) / 2;
        RestPlateStart = restStart - m.SidePad;
        RestPlateEnd = restStart + restLength + m.SidePad;

        // ── 放大布局：照搬 smoothui 的 Dock 实现（有源码可对照）──
        // https://github.com/educlopez/smoothui/blob/main/packages/smoothui/components/dock/index.tsx
        //
        // centreAt(i) = 静止中心 + gain * (∫falloff(i 到指针) - centreShift)
        //   · 每个图标只看"自己到指针的距离"，**不累加**左边图标的增量
        //     （累加会让左边任何一个放大都把右边整排推走）
        //   · centreShift 用**首尾两个图标**的解析积分求居中补偿，不取样固定几个，
        //     所以指针移动时它是连续函数，没有索引跳变带来的阶跃
        double gain = amount * (m.MaxSize / s - 1);
        double distance = m.Range * rangeScale;
        double gain2 = amount2 * (m.MaxSize / s - 1);
        double distance2 = m.Range * rangeScale2;

        double pos = restStart;
        _fixedLeft = double.PositiveInfinity;
        _fixedRight = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            _restStarts[i] = pos;
            Sizes[i] = (slots[i].IsIcon ? s : m.SeparatorWidth) * slots[i].Presence;
            Starts[i] = pos;
            if (slots[i].Fixed && slots[i].IsIcon && slots[i].Presence > 0)
            {
                // 固定项（Start）的静止命中区间：从整块板左沿（含 SidePad）到图标右沿 + 半个间隙。
                // 用静止坐标算，不随放大动画变化，避免指针停在左缘时放大/静止来回切导致抖动。
                _fixedLeft = Math.Min(_fixedLeft, restStart - m.SidePad);
                _fixedRight = Math.Max(_fixedRight, pos + s * slots[i].Presence + g * 0.5);
            }
            pos += _restSlots[i];
        }

        double shift = 0;
        bool magnifying = gain > 0.0001 && pointer is double && n > 1;
        // 居中补偿（smoothui 的 centreShift）**故意不用**。
        // 它的前提是"容器宽度固定 = 静止宽度"，图标放大后会溢出，所以要拉回中心。
        // 我们的 length 是整个窗口宽，Dock 内容只有一半不到，放大根本不会溢出 ——
        // 而 shift 只在指针位于 Dock 正中时才为 0，一旦偏离中线（左右数量/宽度不对称）
        // 它就把一个随指针连续变化的位移加到整排上，那正是滑动时的抖动。
        // 去掉之后：Starts[i] = restStart + centre，左边界恒等于静止位置，零漂移。

        // 呼吸：breatheIndex 是呼吸图标的**索引**。
        // 之前传的是坐标，而那个坐标来自上一帧放大后的 Starts，和这里的静止相对坐标
        // 不是同一个系，delta 能差出一百多，Falloff 直接归零 —— 表现就是"呼吸完全看不到"。
        // 传索引就没有任何坐标换算问题。
        bool breathing = gain2 > 0.0001 && breatheIndex >= 0 && breatheIndex < n && n > 1;

        // 图标在静止坐标系里的中心 = 槽位起点 + **图标自身**宽度的一半。
        // 不能再用 _restSlots[i] / 2：槽位宽度里带了"自己右侧那份间隙"，
        // 直接除以 2 会让整排向右偏半个 Gap（IconSize 48 时 4.08 DIU，左右边距差 8.16）。
        for (int i = 0; i < n; i++)
        {
            if (!slots[i].IsIcon) continue;
            double centreRest = _restStarts[i] - restStart + s * slots[i].Presence / 2;

            double scale = 1;
            double centre = centreRest;
            // 固定项（Dock 最左的 Start/启动台图标）：自己不吃悬停放大、不参与呼吸缩放，
            // 但和别的图标一样按位移积分让位，旁边的图标放大时布局照样优雅地推开它。
            bool fixedSlot = slots[i].Fixed;
            if (magnifying)
            {
                double delta = centreRest - (pointer!.Value - restStart);
                if (!fixedSlot) scale += gain * Falloff(delta, distance);
                centre += gain * (FalloffIntegral(delta, distance) - shift);
            }

            if (breathing && !fixedSlot)
            {
                // 幅度满幅 BreatheScale（18%），乘 amount2（0..1 的呼吸曲线）才有起伏。
                // 位置一概不动（不改 centre），所以呼吸期间整排零位移。
                // 我们的 Gap 是 13.5%，18% 只压进 4.5%（约 2px），肉眼几乎看不出重叠。
                double breatheCentre = _restStarts[breatheIndex] - restStart
                                       + (slots[breatheIndex].IsIcon ? s : m.SeparatorWidth) * slots[breatheIndex].Presence / 2;
                double delta2 = centreRest - breatheCentre;
                scale += BreatheScale * amount2 * Falloff(delta2, distance2);
            }
            // 两个 bump 叠起来最多到"悬停最大尺寸"，不再往上涨
            scale = Math.Min(scale, m.MaxSize / s);
            Sizes[i] = s * slots[i].Presence * scale;
            Starts[i] = restStart + centre - Sizes[i] / 2;
        }

        // 槽位（ItemAt / 相邻间隙用）：一格 = 从本图标左边到下一个图标左边
        for (int i = 0; i < n; i++)
        {
            _magSlots[i] = i < n - 1
                ? Math.Max(Sizes[i], Starts[i + 1] - Starts[i])
                : Sizes[i];
        }

        // 不越出屏幕：整排一起平移（只在贴边时触发，中间滑动时恒不生效）
        if (n > 0)
        {
            double left = Starts[0] - m.SidePad;
            double right = Starts[n - 1] + Sizes[n - 1] + m.SidePad;
            if (left < 0) { for (int i = 0; i < n; i++) Starts[i] -= left; right -= left; }
            if (right > length) { double d = right - length; for (int i = 0; i < n; i++) Starts[i] -= d; }
        }
        PlateStart = n > 0 ? Starts[0] - m.SidePad : restStart - m.SidePad;
        PlateEnd = n > 0 ? Starts[n - 1] + Sizes[n - 1] + m.SidePad : restStart + restLength + m.SidePad;
    }

    /// <summary>抬余弦衰减：指针处为 1，到影响半径处平缓归零。</summary>
    static double Falloff(double delta, double distance)
    {
        if (distance <= 0) return 0;
        double spread = Math.Abs(delta);
        if (spread >= distance) return 0;
        return (Math.Cos(Math.PI * spread / distance) + 1) * 0.5;
    }

    /// <summary>衰减函数的解析积分（smoothui 的 falloffIntegral）：位移用它算，才和放大量严格对应。</summary>
    static double FalloffIntegral(double delta, double distance)
    {
        if (distance <= 0) return 0;
        double sign = delta < 0 ? -1 : 1;
        double spread = Math.Min(Math.Abs(delta), distance);
        return sign * (distance / (2 * Math.PI) * Math.Sin(Math.PI * spread / distance) + spread * 0.5);
    }

    /// <summary>Index of the entry at <paramref name="u"/> (gaps belong to the nearer entry), or -1.</summary>
    public int ItemAt(double u)
    {
        // 放大时相邻图标可能局部重叠；后面的项在 Canvas 里后绘制、盖在上面，命中也要从后往前找，
        // 否则点到视觉上位于顶层的图标却触发前一个。
        for (int i = Starts.Length - 1; i >= 0; i--)
        {
            if (_magSlots[i] <= 0.01) continue;
            double gapAfter = _magSlots[i] - Sizes[i];
            double gapBefore = i == 0 ? 0 : _magSlots[i - 1] - Sizes[i - 1];
            if (u >= Starts[i] - gapBefore / 2 && u <= Starts[i] + Sizes[i] + gapAfter / 2) return i;
        }
        return -1;
    }

    /// <summary>
    /// 图标多/尺寸大时的回退：如果按配置尺寸排出来的整排（静止 + 最坏悬停位置）会碰到/越过屏幕
    /// 安全边距，就按比例缩小实际图标尺寸（放大比例不变），保证所有图标都在屏幕内、点击命中不跑偏。
    /// 只在配置/图标数/可用长度变化时调用，不进逐帧渲染路径。
    /// </summary>
    public static DockMetrics FitMetrics(DockMetrics configured, IReadOnlyList<DockSlot> slots, double length, double safeMargin = 8)
    {
        if (slots.Count == 0 || length <= 0 || configured.IconSize <= 0) return configured;
        double ratio = configured.IconSize > 0 ? configured.MaxSize / configured.IconSize : 1;
        ratio = Math.Max(1, ratio);
        DockMetrics Make(double icon) => new(icon, icon * ratio, configured.EdgeGapOverride);
        if (Fits(configured)) return configured;

        double lo = 6, hi = configured.IconSize;
        if (!Fits(Make(lo))) return Make(lo);
        for (int step = 0; step < 18; step++)
        {
            double mid = (lo + hi) / 2;
            if (Fits(Make(mid))) lo = mid;
            else hi = mid;
        }
        return Make(lo);

        bool Fits(DockMetrics m)
        {
            var probe = new DockLayout();
            probe.Compute(m, slots, length, null, 0);
            if (probe.PlateStart < safeMargin - 0.5 || probe.PlateEnd > length - safeMargin + 0.5) return false;
            if (m.MaxSize <= m.IconSize + 0.01) return true;
            var rest = probe.Starts;
            var sizes = probe.Sizes;
            for (int i = 0; i < rest.Length; i++)
            {
                if (sizes[i] <= 0.01) continue;
                double centre = rest[i] + sizes[i] / 2;
                probe.Compute(m, slots, length, centre, 1);
                if (probe.PlateStart < safeMargin - 0.5 || probe.PlateEnd > length - safeMargin + 0.5) return false;
            }
            return true;
        }
    }

    /// <summary>一个高斯放大 bump 在某个槽位上的增量（0 表示不在影响半径内）。</summary>
    static double Bump(double? centre, double amount, double rangeScale, double slotCentre, DockMetrics m, double iconSize)
    {
        if (centre is not double c || amount <= 0) return 0;
        double range = m.Range * rangeScale;
        double d = Math.Abs(c - slotCentre);
        if (d >= range) return 0;
        return (m.MaxSize / iconSize - 1) * (1 + Math.Cos(Math.PI * d / range)) / 2 * amount;
    }
}
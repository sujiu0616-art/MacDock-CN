namespace MacDock.Core;

/// <summary>
/// 最大化/贴靠覆盖模式下，灵动岛随顶部 Dock 收回时的“缩小到顶”退场规则（2026-12-20 用户定案）：
///   0.15s 跟随让位 → 0.25s 胶囊收成带封面和播放进度环的小圆 → 0.35s 越来越小、最后到顶隐藏，
/// 合计 0.75s。小圆收起阶段参考 iOS 返回桌面的退出曲线（加速内收的 ease-in），不是匀速平移。
/// 这里只放纯数字/纯函数，动画状态机留在 MusicIslandWindow。
/// </summary>
internal static class IslandMinimal
{
    public const double FollowSeconds = 0.15;
    public const double MorphSeconds = 0.25;
    public const double ShrinkSeconds = 0.35;
    public const double TotalSeconds = FollowSeconds + MorphSeconds + ShrinkSeconds;

    /// <summary>小圆直径（DIU）= 胶囊高度，圆角天然是 h/2。</summary>
    public const double CircleDiameterDiu = 36;
    /// <summary>小圆中央的封面直径（DIU）。</summary>
    public const double CoverDiameterDiu = 26;
    /// <summary>播放进度环：线宽 / 距小圆外沿的内缩 / 环半径（环中心到圆心）。</summary>
    public const double RingStrokeDiu = 2.0;
    public const double RingInsetDiu = 1.5;
    public const double RingRadiusDiu = CircleDiameterDiu / 2 - RingInsetDiu - RingStrokeDiu / 2;

    /// <summary>
    /// 吸附感：小圆中心在缩小同时被额外向上拉过屏幕上沿的距离（DIU），让圆在末段被顶边“吸进去”裁掉，
    /// 而不是在屏幕内缩成一个点。圆心从 25 拉到 -6，半径同时缩到 0。
    /// </summary>
    public const double SuctionPullDistanceDiu = 31;
    /// <summary>吸附时轻微的纵向拉伸（Apple 流体界面的弹性挤压感）：峰值约 7.5% 高、3% 窄。</summary>
    public const double SuctionStretchX = 0.03;
    public const double SuctionStretchY = 0.075;

    /// <summary>吸附上拉进度：比尺寸缩小稍晚一点发力（e^1.15），末段更急地被顶边吸走。</summary>
    public static double SuctionPull(double exitProgress)
    {
        double e = Math.Clamp(exitProgress, 0, 1);
        return Math.Pow(e, 1.15);
    }

    /// <summary>吸附拉伸包络：起止均为 0，中段峰值 1（配合 SuctionStretchX/Y 得到轻微拉长）。</summary>
    public static double SuctionStretch(double exitProgress)
    {
        double e = Math.Clamp(exitProgress, 0, 1);
        return Math.Sin(Math.PI * e);
    }

    /// <summary>某一段内的归一化进度（0..1）。</summary>
    public static double PhaseProgress(double elapsedSeconds, double startSeconds, double durationSeconds)
    {
        if (durationSeconds <= 0) return elapsedSeconds >= startSeconds ? 1 : 0;
        return Math.Clamp((elapsedSeconds - startSeconds) / durationSeconds, 0, 1);
    }

    /// <summary>
    /// iOS 返回桌面式的退出曲线：加速内收的 ease-in，等价 cubic-bezier(0.4, 0, 1, 1)。
    /// 输入是时间进度 x（0..1），返回已完成比例 y（0..1）；y 在末段增长最快，正好让圆“越来越小”直到收没。
    /// </summary>
    public static double IosHomeExitCurve(double x)
    {
        x = Math.Clamp(x, 0, 1);
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        // P0=(0,0) P1=(0.4,0) P2=(1,1) P3=(1,1)
        // x(t) = 1.2t + 0.6t² - 0.8t³, y(t) = 3t² - 2t³
        const double X1 = 0.4;
        const double C1 = 3 * X1;
        const double C2 = 3 - 6 * X1;
        const double C3 = 3 * X1 - 2;
        double t = x;
        for (int i = 0; i < 8; i++)
        {
            double xt = ((C3 * t + C2) * t + C1) * t;
            double dx = (3 * C3 * t + 2 * C2) * t + C1;
            if (Math.Abs(dx) < 1e-6) break;
            double next = t - (xt - x) / dx;
            if (next < 0 || next > 1) next = Math.Clamp(next, 0, 1);
            if (Math.Abs(next - t) < 1e-7) { t = next; break; }
            t = next;
        }
        return t * t * (3 - 2 * t);
    }
}

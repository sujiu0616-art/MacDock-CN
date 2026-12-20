using System;

namespace MacDock.Core;

/// <summary>
/// 顶部自动隐藏 Dock 与灵动岛共享顶边舞台时的垂直让位几何（纯函数，便于单测）。
///
/// Dock 身体底边必须按**当前实际放大程度**算（<paramref name="magnify"/>），不能拿静态
/// <see cref="DockMetrics.MaxSize"/>：Dock 收起后鼠标不在上面、放大早已回到静止尺寸，若仍按最大
/// 放大尺寸再减滑移距离，底边还会停在屏幕内，灵动岛就被永久压下去（高倍率时尤其明显）。
/// </summary>
internal static class IslandDockYield
{
    /// <summary>Dock 收起滑出时比板底多滑的距离（DIU）。</summary>
    public const double RetractExtra = 6;

    /// <summary>Dock 可见部分在屏幕坐标里的底边（相对 Dock 窗口顶部的 DIU）；&lt;= 0 表示整块已滑出屏幕。</summary>
    public static double VisualBottom(DockMetrics m, double magnify, double hide)
    {
        double currentIcon = m.IconSize + (m.MaxSize - m.IconSize) * Math.Clamp(magnify, 0, 1);
        double bodyBottom = Math.Max(m.EdgeGap + m.PlateThickness, m.EdgeGap + m.Pad + currentIcon);
        double slide = Math.Clamp(hide, 0, 1) * (m.EdgeGap + m.PlateThickness + RetractExtra);
        return bodyBottom - slide;
    }

    /// <summary>灵动岛在 Dock 下方让位时的上沿（DIU，相对 Dock 窗口顶部）。</summary>
    public static double YieldTopDiu(DockMetrics m, double magnify, double hide, double gapDiu) =>
        VisualBottom(m, magnify, hide) + gapDiu;
}

using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// How a view publishes its curve and how a surface asks whether the pointer is on a link.
///
/// Both sides go through here so the capability probe lives in exactly one place, and so neither side has to
/// know which Helper type a given project uses. A link whose Helper does not implement
/// <see cref="ILinkHitTestable"/> answers <see langword="false"/> and is simply never hit — that is the whole
/// cost of not opting in.
/// </summary>
public static class LinkHitTestEx
{
    /// <summary>
    /// How far from the drawn line a point still counts as on the link, in canvas units — the radius every
    /// adapter's hand-rolled test used, now defined once. It is deliberately not scaled by zoom: a pointer is a
    /// physical thing, and the demos never scaled it either.
    /// </summary>
    public const double DefaultHitRadius = 6d;

    /// <summary>
    /// The link's hit-test capability, or <see langword="null"/> when its Helper does not implement one.
    /// </summary>
    public static ILinkHitTestable? HitTarget(this ILinkComponent link)
        => link.GetHelper() as ILinkHitTestable;

    /// <summary>
    /// Publishes the curve this link's view drew, so surfaces can hit-test it.
    ///
    /// Call it wherever the view (re)builds its geometry — publishing is a reference store, not a copy, so it
    /// is safe to call on every render. The curve's coordinates must be in the space the surface will query in.
    /// </summary>
    /// <param name="link">The link being drawn.</param>
    /// <param name="curve">The flattened curve, or <see langword="null"/> to retract it.</param>
    /// <param name="visual">
    /// The control that drew it, when the platform has one per link — what the surface focuses on hover, so the
    /// Delete key has a route to bubble, and how an immediate-mode layer knows this link is already painted. Leave
    /// it <see langword="null"/> where one surface draws every link.
    /// </param>
    /// <code>
    /// link.PublishCurve(LinkCurve.BuildLinkCubic(link, StartLeft, StartTop, EndLeft, EndTop, pullMinimum), this);
    /// </code>
    public static void PublishCurve(this ILinkComponent link, LinkCurve? curve, object? visual = null)
        => link.HitTarget()?.SetCurve(curve, visual);

    /// <summary>
    /// Whether the point lies on this link, within <paramref name="radius"/>.
    ///
    /// Gated on visibility plus a published curve, and deliberately <b>not</b> on anchor measurement: the
    /// published curve is the evidence that something was painted there, because every link view retracts it
    /// (<see cref="PublishCurve"/>(<see langword="null"/>)) on the paths where it draws nothing. Asking whether
    /// the endpoints were measured instead would answer for the model, not for the drawing — and at least one
    /// platform derives its port positions from the model and never writes a slot anchor at all.
    /// </summary>
    public static bool HitTest(this ILinkComponent link, double x, double y, double radius = DefaultHitRadius)
    {
        if (!link.IsVisible) return false;
        return link.HitTarget()?.Contains(x, y, radius) ?? false;
    }

    /// <summary>
    /// The topmost link under the point among the tree's currently realized links, or <see langword="null"/>.
    ///
    /// This is the whole per-surface loop the seven demos used to write for themselves. It walks
    /// <c>VisibleItems</c> — the virtualized set, not the tree — from the back, because the last drawn link is
    /// the one on top, and skips the tree's own drag preview: the rubber band sits under the pointer by
    /// construction and must never be the thing that answers.
    ///
    /// The same order is produced from <see cref="LinkHitIndex"/>: the index only narrows the candidates to the
    /// links whose published bounds reach the point, and the three rules above run on them unchanged. A tree whose
    /// link helpers do not publish change notifications falls back to the literal walk.
    ///
    /// A node card is opaque, so a link that passes underneath one is not drawn there and does not answer
    /// either — see <c>IsCoveredByANode</c>. A link's own port is the exception: the port is drawn on
    /// the card's edge, and stopping on it still means "this link".
    /// </summary>
    /// <param name="tree">The tree to search.</param>
    /// <param name="x">Point x, in the same space the links published their curves in.</param>
    /// <param name="y">Point y, same space.</param>
    /// <param name="radius">Reach either side of the drawn line; <see cref="DefaultHitRadius"/> by default.</param>
    public static ILinkComponent? HitTestVisibleLinks(
        this ITreeComponent tree, double x, double y, double radius = DefaultHitRadius)
    {
        var helper = tree.GetHelper();
        if (helper is null) return null;

        var dragPreview = tree.VirtualLink;

        // 空间索引只负责把候选缩到指针附近；命中、图层、遮挡与最上层规则仍按 VisibleItems 倒序逐条判 ——
        // 与线性遍历同一条代码路径，所以两条路的结果不可能分叉。索引顺手把可见集返回，省掉第二次 getter。
        var index = LinkHitIndexCache.For(tree);
        var items = index.CollectCandidates(helper, x, y, radius, CandidateBuffer);
        if (items is null) return null;

        if (index.IsUsable)
        {
            var visibleNodes = index.VisibleNodes;
            foreach (var link in CandidateBuffer)
            {
                if (ReferenceEquals(link, dragPreview)) continue;
                if (!link.HitTest(x, y, radius)) continue;
                if (IsCoveredByANode(visibleNodes, link, x, y, radius)) continue;
                return link;
            }

            return null;
        }

        // 没有索引能力（自定义 Helper 未实现 ILinkCurveObservable）：保持原来的线性遍历。
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is not ILinkComponent link) continue;
            if (ReferenceEquals(link, dragPreview)) continue;
            if (!link.HitTest(x, y, radius)) continue;
            if (IsCoveredByANode(items, link, x, y, radius)) continue;
            return link;
        }

        return null;
    }

    // 候选列表按线程复用：一次查询是同步的，返回前不会再有第二趟。
    [ThreadStatic] private static List<ILinkComponent>? candidateBuffer;

    private static List<ILinkComponent> CandidateBuffer => candidateBuffer ??= [];

    /// <summary>
    /// Whether a node card is drawn over <paramref name="x"/>/<paramref name="y"/>, in which case the link
    /// underneath is not the thing the pointer is on.
    /// </summary>
    /// <remarks>
    /// Only the realized set is consulted — being in <c>VisibleItems</c> is itself the evidence that the node is
    /// on screen, so a node that is not in it cannot cover anything. A point within <paramref name="radius"/> of the link's <b>own</b> ports is never
    /// covered: ports are drawn on the card's edge, and stopping on one is still aiming at this link.
    /// </remarks>
    private static bool IsCoveredByANode(
        IList<IWorkflowComponent> items, ILinkComponent link, double x, double y, double radius)
    {
        if (NearOwnPort(link, x, y, radius))
        {
            return false;
        }

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is not INodeComponent node)
            {
                continue;
            }

            if (Covers(node, x, y))
            {
                return true;
            }
        }

        return false;
    }

    // 已索引路径：只看可见节点本身，不再为了找节点而越过整张可见集里的连线。
    private static bool IsCoveredByANode(
        List<INodeComponent> nodes, ILinkComponent link, double x, double y, double radius)
    {
        if (NearOwnPort(link, x, y, radius))
        {
            return false;
        }

        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            if (Covers(nodes[i], x, y))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Covers(INodeComponent node, double x, double y)
    {
        var left = node.Anchor.Horizontal;
        var top = node.Anchor.Vertical;
        return x >= left && x <= left + node.Size.Width && y >= top && y <= top + node.Size.Height;
    }

    private static bool NearOwnPort(ILinkComponent link, double x, double y, double radius)
        => Within(link.Sender, x, y, radius) || Within(link.Receiver, x, y, radius);

    private static bool Within(ISlotComponent? slot, double x, double y, double radius)
    {
        if (slot is null) return false;

        var dx = x - slot.Anchor.Horizontal;
        var dy = y - slot.Anchor.Vertical;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }
}

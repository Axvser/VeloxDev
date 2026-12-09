using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base link handler that forwards every method to the next handler.</summary>
public abstract class LinkScopeHandlerBase : ILinkScopeHandler
{
    /// <inheritdoc />
    public virtual void SetCurve(ILinkComponent link, LinkCurve? curve, object? visual, LinkCurveNext next)
        => next(link, curve, visual);

    /// <inheritdoc />
    public virtual bool Contains(
        ILinkComponent link, double x, double y, double radius, LinkHitNext next)
        => next(link, x, y, radius);

    /// <inheritdoc />
    public virtual void Delete(ILinkComponent link, LinkActionNext next) => next(link);
}

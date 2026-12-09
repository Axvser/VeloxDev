using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Graph-scoped link method customization.</summary>
public interface ILinkScopeHandler
{
    /// <summary>Sets the link curve.</summary>
    void SetCurve(ILinkComponent link, LinkCurve? curve, object? visual, LinkCurveNext next);

    /// <summary>Tests whether a point is within the link's hit area.</summary>
    bool Contains(ILinkComponent link, double x, double y, double radius, LinkHitNext next);

    /// <summary>Deletes the link.</summary>
    void Delete(ILinkComponent link, LinkActionNext next);
}

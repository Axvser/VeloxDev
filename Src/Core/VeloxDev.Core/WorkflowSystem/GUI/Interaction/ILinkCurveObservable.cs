using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Optional capability of a link's Helper: it says when the curve it published changed, so a shared hit-test index
/// can follow one link's geometry without re-reading every link.
/// </summary>
/// <remarks>
/// <para>
/// Separate from <see cref="ILinkHitTestable"/> so an existing helper is not forced to implement it; a link whose
/// helper does not answer here is simply not indexed, and the surface falls back to the linear walk.
/// </para>
/// <para>
/// The signal is the publish itself, not the drawn frame: <see cref="ILinkHitTestable.SetCurve"/> is where the
/// geometry is replaced, and it is the same object <see cref="ILinkHitTestable.Contains"/> measures against, so a
/// notification can never describe a different curve from the one being hit-tested.
/// </para>
/// </remarks>
/// <seealso cref="LinkHitTestEx"/>
public interface ILinkCurveObservable
{
    /// <summary>How many times the helper has published a curve; it only ever increases.</summary>
    int CurveVersion { get; }

    /// <summary>Raised after <see cref="ILinkHitTestable.SetCurve"/> stores a different curve, or retracts one.</summary>
    event EventHandler? CurveChanged;
}

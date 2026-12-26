namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Optional companion capability for an <see cref="ISurfaceScrollHost"/> whose scroll coordinates can start below
/// zero (for example a host that subtracts a fixed ruler reserve from the native scroll offset).
/// </summary>
public interface ISurfaceScrollHostRange
{
    /// <summary>Smallest horizontal offset the host can represent.</summary>
    double HorizontalMinimum { get; }

    /// <summary>Smallest vertical offset the host can represent.</summary>
    double VerticalMinimum { get; }
}

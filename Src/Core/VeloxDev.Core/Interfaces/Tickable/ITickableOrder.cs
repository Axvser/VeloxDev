namespace VeloxDev.TimeLine;

/// <summary>
/// Optional ordering contract for an <see cref="ITickable"/>: behaviours are dispatched in ascending
/// <see cref="Order"/>, and behaviours with equal order keep their registration order. A behaviour that does not
/// implement this interface runs at order 0.
/// </summary>
public interface ITickableOrder
{
    /// <summary>
    /// The execution order across the update, late-update and fixed-update stages. Lower values run first.
    /// </summary>
    int Order { get; }
}

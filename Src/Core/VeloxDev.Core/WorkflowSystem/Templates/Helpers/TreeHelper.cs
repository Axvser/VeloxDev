using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.TimeLine;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// [ Component Helper ] Provide standard supports for Tree Component
/// </summary>
public class TreeHelper : TreeHelper<ITreeComponent>
{
    /// <summary>Creates a helper with virtualization off.</summary>
    public TreeHelper() : base()
    {

    }

    /// <summary>Creates a helper with virtualization on.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public TreeHelper(double cellSize) : base(cellSize)
    {

    }

    /// <summary>Creates a helper with virtualization on and an explicit prefetch range.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    /// <param name="prefetchRange">The static prefetch range, in canvas units, added around each virtualization query region; zero disables it.</param>
    public TreeHelper(double cellSize, double prefetchRange) : base(cellSize, prefetchRange)
    {

    }
}

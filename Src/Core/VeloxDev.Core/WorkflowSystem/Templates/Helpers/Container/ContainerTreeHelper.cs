using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The default tree helper when no explicit <c>[WorkflowBuilder.Tree&lt;THelper&gt;]</c> is supplied. It owns the
/// tree's graph scope and forwards the workflow's customization surfaces to the handlers registered there.
/// </summary>
public class ContainerTreeHelper : ContainerTreeHelper<ITreeComponent>
{
    /// <summary>Creates a helper with virtualization off.</summary>
    public ContainerTreeHelper() : base()
    {
    }

    /// <summary>Creates a helper with virtualization on.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public ContainerTreeHelper(double cellSize) : base(cellSize)
    {
    }

    /// <summary>Creates a helper with virtualization on and an explicit prefetch range.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    /// <param name="prefetchRange">The static prefetch range, in canvas units, added around each virtualization query region; zero disables it.</param>
    public ContainerTreeHelper(double cellSize, double prefetchRange) : base(cellSize, prefetchRange)
    {
    }
}

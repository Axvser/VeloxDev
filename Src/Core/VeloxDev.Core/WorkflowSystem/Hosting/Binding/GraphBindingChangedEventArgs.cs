using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>One graph-host transition for a component.</summary>
public sealed class GraphBindingChangedEventArgs : EventArgs
{
    public GraphBindingChangedEventArgs(IGraphServiceHost? host, int generation)
    {
        Host = host;
        Generation = generation;
    }

    /// <summary>The effective graph host, or <c>null</c> when it was removed.</summary>
    public IGraphServiceHost? Host { get; }

    /// <summary>The monotonic generation of this transition.</summary>
    public int Generation { get; }
}

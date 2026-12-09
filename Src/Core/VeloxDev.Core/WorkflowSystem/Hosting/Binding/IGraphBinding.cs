using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>The read/observe side of one component's graph-host binding.</summary>
public interface IGraphBinding
{
    /// <summary>The effective graph host, or <c>null</c>.</summary>
    IGraphServiceHost? Host { get; }

    /// <summary>The latest transition generation.</summary>
    int Generation { get; }

    /// <summary>The current phase.</summary>
    GraphBindingPhase Phase { get; }

    /// <summary>Whether <paramref name="value"/> is still the latest generation.</summary>
    bool IsCurrent(int value);

    /// <summary>Raised synchronously after the effective host changes.</summary>
    event EventHandler<GraphBindingChangedEventArgs>? Changed;
}

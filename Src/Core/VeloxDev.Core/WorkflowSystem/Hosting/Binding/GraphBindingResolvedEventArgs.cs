using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>Carries the binding that a component just resolved.</summary>
public sealed class GraphBindingResolvedEventArgs : EventArgs
{
    /// <summary>Creates the event payload.</summary>
    public GraphBindingResolvedEventArgs(IGraphBinding binding) => Binding = binding;

    /// <summary>The resolved binding.</summary>
    public IGraphBinding Binding { get; }
}

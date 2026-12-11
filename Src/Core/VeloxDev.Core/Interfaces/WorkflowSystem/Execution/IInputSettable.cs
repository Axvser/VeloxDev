
namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The engine-facing seam that supplies each node's <see cref="ITaskContext.Input"/>.
/// </summary>
/// <remarks>
/// Nodes only see the read-only <see cref="ITaskContext.Input"/>. The engine, the node driver and the plan executor
/// write the prepared delivery through this interface, so the node-facing contract has no setter. A custom
/// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.IRuntimeContext"/> implementation must implement this
/// interface when it wants the engine to drive it.
/// </remarks>
public interface IInputSettable
{
    /// <summary>The node's input for the current drive.</summary>
    NodeInput Input { get; set; }
}

using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>One node compensation call: what to undo, on which node, in which session.</summary>
/// <param name="Record">The effect being undone; its output and coordinates are the stable identity.</param>
/// <param name="Node">The component whose compensator is running.</param>
/// <param name="Runtime">The run's session.</param>
public readonly record struct CompensationContext(
    CompensationRecord Record,
    INodeComponent Node,
    IRuntimeContext Runtime);

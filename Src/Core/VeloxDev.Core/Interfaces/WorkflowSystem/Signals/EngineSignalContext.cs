using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Everything a signal handler can read while the engine asks or tells it something.</summary>
/// <param name="Signal">The signal being handled.</param>
/// <param name="Node">The component the engine addresses.</param>
/// <param name="Access">The edge or payload context, when the signal is about an edge.</param>
/// <param name="Compile">The compile-time context, when the signal belongs to the compile phase.</param>
/// <param name="Runtime">The runtime context, when the signal belongs to the run phase.</param>
/// <param name="Payload">An additional payload, when the typed signal does not carry it.</param>
/// <param name="Publisher">The channel a component uses to publish source signals.</param>
public readonly record struct EngineSignalContext(
    IEngineSignal Signal,
    INodeComponent Node,
    IAccessContext? Access,
    ICompileContext? Compile,
    ITaskContext? Runtime,
    object? Payload,
    IEngineSignalPublisher Publisher);
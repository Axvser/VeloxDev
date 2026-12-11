using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>The direction in which an engine slot participates in the compiled edge set.</summary>
[Flags]
public enum EngineSlotRole
{
    /// <summary>The slot is never referenced by an edge.</summary>
    None = 0,

    /// <summary>The slot is a sender on at least one edge.</summary>
    Source = 1,

    /// <summary>The slot is a receiver on at least one edge.</summary>
    Target = 2,

    /// <summary>The slot acts as both sender and receiver on different edges.</summary>
    Both = Source | Target,
}

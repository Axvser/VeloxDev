namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Identifies an engine node by its dense engine id.</summary>
public readonly struct EngineNodeId
{
    /// <summary>Creates an id from the dense engine index.</summary>
    /// <param name="value">The engine node id.</param>
    public EngineNodeId(int value) => Value = value;

    /// <summary>The dense engine index.</summary>
    public int Value { get; }
}

/// <summary>Identifies an engine edge by its plan edge id.</summary>
public readonly struct EngineEdgeId
{
    /// <summary>Creates an id from the plan edge id.</summary>
    /// <param name="value">The plan edge id.</param>
    public EngineEdgeId(int value) => Value = value;

    /// <summary>The plan edge id.</summary>
    public int Value { get; }
}

/// <summary>Identifies an engine slot by its dense engine id.</summary>
public readonly struct EngineSlotId
{
    /// <summary>Creates an id from the dense engine index.</summary>
    /// <param name="value">The engine slot id.</param>
    public EngineSlotId(int value) => Value = value;

    /// <summary>The dense engine index.</summary>
    public int Value { get; }
}

/// <summary>Identifies an engine loop region by its plan region id.</summary>
public readonly struct EngineLoopRegionId
{
    /// <summary>Creates an id from the plan region id.</summary>
    /// <param name="value">The plan region id.</param>
    public EngineLoopRegionId(int value) => Value = value;

    /// <summary>The plan region id.</summary>
    public int Value { get; }
}

namespace VeloxDev.WorkflowSystem;

/// <summary>Who originates a signal.</summary>
public enum EngineSignalDirection
{
    /// <summary>The engine asks or tells a component.</summary>
    EngineToComponent = 0,

    /// <summary>A component reports or requests something from the engine.</summary>
    ComponentToEngine = 1,
}
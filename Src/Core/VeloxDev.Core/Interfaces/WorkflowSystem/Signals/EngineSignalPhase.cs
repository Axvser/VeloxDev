namespace VeloxDev.WorkflowSystem;

/// <summary>The phase a signal belongs to.</summary>
public enum EngineSignalPhase
{
    /// <summary>The signal is produced or consumed while a graph is compiled.</summary>
    Compile = 0,

    /// <summary>The signal is produced or consumed while a compiled graph runs.</summary>
    Runtime = 1,
}
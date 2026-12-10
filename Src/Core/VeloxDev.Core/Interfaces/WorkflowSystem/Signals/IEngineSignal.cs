namespace VeloxDev.WorkflowSystem;

/// <summary>The non-generic identity of an engine signal.</summary>
public interface IEngineSignal
{
    /// <summary>The diagnostic kind.</summary>
    EngineSignalKind Kind { get; }

    /// <summary>The phase the signal belongs to.</summary>
    EngineSignalPhase Phase { get; }

    /// <summary>Who originates the signal.</summary>
    EngineSignalDirection Direction { get; }
}
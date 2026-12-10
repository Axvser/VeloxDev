namespace VeloxDev.WorkflowSystem;

/// <summary>The severity of a <see cref="WorkflowDiagnostic"/>.</summary>
public enum WorkflowDiagnosticLevel
{
    /// <summary>Informational.</summary>
    Info = 0,

    /// <summary>The pipeline continues, but the caller should look at it.</summary>
    Warning = 1,

    /// <summary>The operation cannot produce a trustworthy result.</summary>
    Error = 2,
}
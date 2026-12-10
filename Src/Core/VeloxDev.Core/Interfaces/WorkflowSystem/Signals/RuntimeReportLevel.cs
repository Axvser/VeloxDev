namespace VeloxDev.WorkflowSystem;

/// <summary>The level of a component's runtime report.</summary>
public enum RuntimeReportLevel
{
    /// <summary>Informational; the run continues and no result is changed.</summary>
    Log = 0,

    /// <summary>A warning; the run continues and the value is passed through.</summary>
    Warning = 1,

    /// <summary>An error; the run's redirect or stop policy decides what happens next.</summary>
    Error = 2,
}
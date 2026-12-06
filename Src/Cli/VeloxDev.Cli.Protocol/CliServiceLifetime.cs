namespace VeloxDev.Cli.Protocol;

/// <summary>How the workflow service container creates a registered service.</summary>
public enum CliServiceLifetime
{
    /// <summary>One instance for the scope.</summary>
    Singleton = 0,

    /// <summary>One instance per resolved scope.</summary>
    Scoped = 1,

    /// <summary>A new instance for every resolution.</summary>
    Transient = 2,
}

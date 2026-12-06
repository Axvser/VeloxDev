namespace VeloxDev.Cli.Protocol;

/// <summary>The workflow service scope a plugin registration belongs to.</summary>
public enum CliServiceScope
{
    /// <summary>Process-wide services: helper locators, bindings and configuration shared by every tree.</summary>
    Application = 0,

    /// <summary>One workflow tree: graph-owned helpers and binding behaviours.</summary>
    Graph = 1,

    /// <summary>One compiled run or node execution: observers, retry policies, error sinks and gates.</summary>
    Runtime = 2,

    /// <summary>One compilation: compile-time validators and context configurators.</summary>
    Compile = 3,
}

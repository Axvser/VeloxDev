using System;

namespace VeloxDev.Cli.Protocol;

/// <summary>What the running CLI host can do for a plugin.</summary>
/// <remarks>
/// A plugin reads <see cref="ICliHostContext.Capabilities"/> instead of inferring the host shape from
/// <see cref="ICliHostContext.Workspace"/> or <see cref="ICliHostContext.ExecutionEnabled"/>. The capability
/// set describes the host, not a security policy: allowlists and trust decisions stay inside the CLI.
/// </remarks>
[Flags]
public enum CliHostCapabilities
{
    /// <summary>No capability is advertised.</summary>
    None = 0,

    /// <summary>The plugin runs inside a task worker with a <see cref="ICliTaskContext"/>.</summary>
    TaskMode = 1 << 0,

    /// <summary>The host exposes node execution; <see cref="ICliHostContext.ExecutionEnabled"/> agrees with this flag.</summary>
    Execution = 1 << 1,

    /// <summary>The host exposes at least one generic component command.</summary>
    Commands = 1 << 2,

    /// <summary>The host is a Streamable HTTP MCP server rather than a stdio process.</summary>
    Http = 1 << 3,

    /// <summary>The host exposes metrics.</summary>
    Metrics = 1 << 4,

    /// <summary>A worker sandbox backend is active.</summary>
    Sandbox = 1 << 5,

    /// <summary>The host may restore manifest-declared NuGet packages.</summary>
    PackageRestore = 1 << 6,

    /// <summary>The host removed mutation and execution tools for this session.</summary>
    ReadOnly = 1 << 7,
}

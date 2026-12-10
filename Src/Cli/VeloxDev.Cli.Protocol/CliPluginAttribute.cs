using System;

namespace VeloxDev.Cli.Protocol;

/// <summary>Declares the metadata the CLI reads before it creates a plugin instance.</summary>
/// <remarks>
/// <para>
/// The attribute is optional. A plugin without it is treated as a legacy plugin: no contract version, no required
/// capabilities and no ordering. A plugin that declares a <see cref="ProtocolVersion"/> newer than
/// <see cref="CliProtocol.Version"/> is refused before its constructor runs.
/// </para>
/// <para>
/// <see cref="DependsOn"/> names other plugins by their <see cref="Name"/>. The CLI initializes dependencies first
/// and rejects a missing dependency or a cycle at startup.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class CliPluginAttribute : Attribute
{
    /// <summary>Creates the attribute with the plugin's stable diagnostic name.</summary>
    /// <param name="name">The name used in diagnostics, ordering and <see cref="DependsOn"/>.</param>
    public CliPluginAttribute(string name) => Name = name;

    /// <summary>The plugin's stable diagnostic name.</summary>
    public string Name { get; }

    /// <summary>An optional plugin version shown in host diagnostics.</summary>
    public string? Version { get; set; }

    /// <summary>The contract version the plugin was built against; defaults to <see cref="CliProtocol.Version"/>.</summary>
    public int ProtocolVersion { get; set; } = CliProtocol.Version;

    /// <summary>Capabilities the plugin needs; the CLI refuses the plugin when any flag is missing.</summary>
    public CliHostCapabilities Requires { get; set; }

    /// <summary>Initialization order within the same dependency level; lower values run first.</summary>
    public int Order { get; set; }

    /// <summary>Names of plugins that must initialize before this one.</summary>
    public string[] DependsOn { get; set; } = Array.Empty<string>();
}

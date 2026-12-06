using System;

namespace VeloxDev.Cli.Protocol;

/// <summary>
/// The contract a node library implements to contribute host services to the VeloxDev CLI.
/// </summary>
/// <remarks>
/// <para>
/// The CLI discovers concrete implementations in the assemblies listed by the archive manifest or
/// <c>--assembly</c>, creates one instance per session through its public parameterless constructor, calls
/// <see cref="Configure"/> before the workflow service container is built, and calls <see cref="Initialize"/>
/// after the root is attached.
/// </para>
/// <para>
/// The workflow tree is deserialized after both calls. A helper locator registered in
/// <see cref="Configure"/> is therefore visible to every node constructor, which is what lets a node whose
/// behaviour lives in a custom helper run without a GUI host.
/// </para>
/// </remarks>
public interface ICliPlugin : IDisposable
{
    /// <summary>A stable name used in diagnostics and error messages.</summary>
    string Name { get; }

    /// <summary>Registers services. Must not resolve services; the container does not exist yet.</summary>
    /// <param name="services">The registry the CLI maps onto its workflow service scopes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    void Configure(ICliServiceRegistry services);

    /// <summary>Called after the workflow service root is attached and before the tree is deserialized.</summary>
    /// <param name="host">The running host: archive path, workspace, execution flag and logging.</param>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> is <see langword="null"/>.</exception>
    void Initialize(ICliHostContext host);
}

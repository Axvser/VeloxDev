using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>How a restore treats a snapshot.</summary>
public sealed class SnapshotRestoreOptions
{
    /// <summary>
    /// Forces a scope different from the document's, or <see langword="null"/> to use the document's scope.
    /// </summary>
    /// <remarks>
    /// The only allowed downgrade is <see cref="SnapshotScope.Engine"/> from a full document: the tree, links and UI
    /// state are dropped and a headless graph is produced. A full restore from an engine document has no tree to
    /// build and is rejected.
    /// </remarks>
    public SnapshotScope? ScopeOverride { get; set; }

    /// <summary>
    /// The archive type keys a restore may create, or <see langword="null"/> for anything registered in this build.
    /// </summary>
    /// <remarks>
    /// A host reading an untrusted document passes the keys it is willing to instantiate. A key outside the list is
    /// rejected before any component is created.
    /// </remarks>
    public IReadOnlyCollection<string>? AllowedTypeKeys { get; set; }
}

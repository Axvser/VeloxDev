using System;
using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// The default <see cref="IComponentFactory"/>: the archive's closed world, with a DI override in front.
/// </summary>
/// <remarks>
/// <para>
/// Resolution is: the registered archive type for the key, then the container's instance for that type, then the
/// generated reader's parameterless construction. A type key never reaches <c>Type.GetType</c> — it is only ever a
/// lookup in the table the source generator filled — so a document cannot name an arbitrary type into existence.
/// </para>
/// <para>
/// The container's instance wins on purpose: a host that registered a configured node, slot, link, tree or helper
/// gets exactly that instance. Register such a service as transient when several descriptors may share a type.
/// </para>
/// </remarks>
public sealed class DefaultComponentFactory : IComponentFactory
{
    private readonly IServiceProvider? services;

    /// <summary>Creates a factory with no container; components come from the generated readers.</summary>
    public DefaultComponentFactory()
    {
    }

    /// <summary>Creates a factory that consults the container before the generated readers.</summary>
    /// <param name="services">The container, or <see langword="null"/>.</param>
    public DefaultComponentFactory(IServiceProvider? services) => this.services = services;

    /// <inheritdoc />
    public bool CanCreate(string typeKey)
        => !string.IsNullOrEmpty(typeKey) && VeloxJsonRegistry.TypeOf(typeKey) is not null;

    /// <inheritdoc />
    public INodeComponent CreateNode(string typeKey)
        => (INodeComponent)Resolve(typeKey, "node", descriptorId: null);

    /// <inheritdoc />
    public ISlotComponent CreateSlot(string typeKey)
        => (ISlotComponent)Resolve(typeKey, "slot", descriptorId: null);

    /// <inheritdoc />
    public ILinkComponent CreateLink(string typeKey)
        => (ILinkComponent)Resolve(typeKey, "link", descriptorId: null);

    /// <inheritdoc />
    public ITreeComponent CreateTree(string typeKey)
        => (ITreeComponent)Resolve(typeKey, "tree", descriptorId: null);

    /// <inheritdoc />
    public INodeHelper? CreateNodeHelper(INodeComponent node, string? helperTypeKey)
        => (INodeHelper?)ResolveHelper(helperTypeKey);

    /// <inheritdoc />
    public ISlotHelper? CreateSlotHelper(ISlotComponent slot, string? helperTypeKey)
        => (ISlotHelper?)ResolveHelper(helperTypeKey);

    /// <inheritdoc />
    public ILinkHelper? CreateLinkHelper(ILinkComponent link, string? helperTypeKey)
        => (ILinkHelper?)ResolveHelper(helperTypeKey);

    /// <inheritdoc />
    public ITreeHelper? CreateTreeHelper(ITreeComponent tree, string? helperTypeKey)
        => (ITreeHelper?)ResolveHelper(helperTypeKey);

    private object Resolve(string typeKey, string category, int? descriptorId)
    {
        var type = Lookup(typeKey, category, descriptorId);

        if (services?.GetService(type) is { } configured) return configured;

        var reader = VeloxJsonRegistry.ReaderFor(type);
        if (reader is null)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.UnknownComponentType,
                $"The {category} type key '{typeKey}' resolved to '{type.FullName}', which this build cannot construct.",
                descriptorId,
                typeKey);
        }

        try
        {
            return reader.Create();
        }
        catch (Exception exception)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.UnknownComponentType,
                $"The {category} type key '{typeKey}' could not be constructed: {exception.Message}",
                descriptorId,
                typeKey,
                exception);
        }
    }

    private object? ResolveHelper(string? helperTypeKey)
    {
        if (string.IsNullOrEmpty(helperTypeKey)) return null;

        var type = VeloxJsonRegistry.TypeOf(helperTypeKey!)
                   ?? throw new WorkflowSnapshotException(
                       WorkflowSnapshotError.UnknownHelperType,
                       $"The helper type key '{helperTypeKey}' names nothing registered in this build.",
                       typeKey: helperTypeKey);

        if (services?.GetService(type) is { } configured) return configured;

        var reader = VeloxJsonRegistry.ReaderFor(type);
        if (reader is null)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.UnknownHelperType,
                $"The helper type key '{helperTypeKey}' resolved to '{type.FullName}', which this build cannot construct.",
                typeKey: helperTypeKey);
        }

        try
        {
            return reader.Create();
        }
        catch (Exception exception)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.UnknownHelperType,
                $"The helper type key '{helperTypeKey}' could not be constructed: {exception.Message}",
                typeKey: helperTypeKey,
                innerException: exception);
        }
    }

    private static Type Lookup(string typeKey, string category, int? descriptorId)
    {
        if (string.IsNullOrEmpty(typeKey))
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.UnknownComponentType,
                $"A {category} descriptor has no type key.",
                descriptorId);
        }

        return VeloxJsonRegistry.TypeOf(typeKey)
               ?? throw new WorkflowSnapshotException(
                   WorkflowSnapshotError.UnknownComponentType,
                   $"The {category} type key '{typeKey}' names nothing registered in this build.",
                   descriptorId,
                   typeKey);
    }
}

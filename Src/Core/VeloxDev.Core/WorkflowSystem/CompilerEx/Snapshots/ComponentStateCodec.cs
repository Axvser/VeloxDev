using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// Captures and re-applies one component's own state as an archive fragment.
/// </summary>
/// <remarks>
/// <para>
/// The fragment is written by the generated archive writer with every outward reference excluded: a node's
/// <c>Parent</c>, a slot's <c>Targets</c>/<c>Sources</c>, a tree's collections and link map, and every helper
/// reference. What remains is the component's own scalar state, so the fragment is topology-free and a cyclic
/// diagram costs no recursion.
/// </para>
/// <para>
/// A type the source generator compiled no writer for cannot be captured. That is explicit: a silent drop would
/// produce a snapshot that looks complete and loses state.
/// </para>
/// </remarks>
internal static class ComponentStateCodec
{
    // 共同排除：所有向外的组件引用与拓扑集合。声明类型精确比较（与 CompiledGraphEx 同一规则），
    // 所以接口声明被丢掉、具体声明不会。
    private static readonly Type[] TopologyExclusions =
    [
        typeof(ITreeComponent),
        typeof(INodeComponent),
        typeof(ISlotComponent),
        typeof(ILinkComponent),
        typeof(ObservableCollection<INodeComponent>),
        typeof(ObservableCollection<ISlotComponent>),
        typeof(ObservableCollection<ILinkComponent>),
        typeof(Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>>),
        typeof(ITreeHelper),
        typeof(INodeHelper),
        typeof(ISlotHelper),
        typeof(ILinkHelper),
    ];

    /// <summary>Engine scope also drops the canvas geometry; full scope keeps anchors and sizes.</summary>
    internal static readonly Type[] EngineExclusions = [.. TopologyExclusions, typeof(Anchor), typeof(Size)];

    /// <summary>Full scope keeps anchors, sizes, channels and state; only outward references are dropped.</summary>
    internal static readonly Type[] FullExclusions = TopologyExclusions;

    /// <summary>Writes a component's topology-free state.</summary>
    /// <param name="component">The component to capture.</param>
    /// <param name="exclusions">The declared member types to leave out.</param>
    /// <returns>The archive fragment.</returns>
    /// <exception cref="WorkflowSnapshotException">The component's type has no archive writer.</exception>
    internal static string Capture(object component, IReadOnlyCollection<Type> exclusions)
    {
        var type = component.GetType();
        if (VeloxJsonRegistry.WriterFor(type) is null)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.ComponentNotArchivable,
                $"'{type.FullName}' has no archive writer and cannot be captured. A component takes part in the " +
                "archive format when the VeloxDev generator compiled a writer for it — see [Archivable].",
                typeKey: WireNameOf(type));
        }

        try
        {
            return VeloxJsonSerializer.Serialize(component, indented: false, exclusions);
        }
        catch (Exception exception) when (exception is not WorkflowSnapshotException)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.ComponentNotArchivable,
                $"'{type.FullName}' could not be captured: {exception.Message}",
                typeKey: WireNameOf(type),
                innerException: exception);
        }
    }

    /// <summary>Applies an archive fragment to an already-created component.</summary>
    /// <param name="target">The component to fill.</param>
    /// <param name="json">The fragment, or empty when the capture omitted state.</param>
    internal static void Populate(object target, string json)
    {
        if (string.IsNullOrEmpty(json)) return;

        try
        {
            VeloxJsonSerializer.Populate(target, json, target.GetType());
        }
        catch (Exception exception) when (exception is not WorkflowSnapshotException)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidData,
                $"'{target.GetType().FullName}' state could not be applied: {exception.Message}",
                typeKey: WireNameOf(target.GetType()),
                innerException: exception);
        }
    }

    /// <summary>The archive wire name of a type, or <see langword="null"/> when it has none.</summary>
    internal static string? WireNameOf(Type type) => VeloxJsonRegistry.NameOf(type);
}

using System.Collections;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// Struct implementation of group data: wraps a read-only dictionary (Key = source Node reference identity,
/// Value = that node's output this run). The engine constructs it and boxes it into
/// <see cref="ITaskContext.Data"/> before driving a join point.
/// </summary>
public readonly struct GroupData : IGroupData
{
    private readonly IReadOnlyDictionary<INodeComponent, object?> _entries;

    /// <summary>Wraps <paramref name="entries"/> as a group-data view.</summary>
    public GroupData(IReadOnlyDictionary<INodeComponent, object?> entries) => _entries = entries;

    /// <summary>Gets the output of the specified source node; throws <see cref="KeyNotFoundException"/> if the source is unregistered (use TryGetValue to read safely).</summary>
    public object? this[INodeComponent key] => _entries[key];

    /// <inheritdoc />
    public IEnumerable<INodeComponent> Keys => _entries.Keys;
    /// <inheritdoc />
    public IEnumerable<object?> Values => _entries.Values;
    /// <inheritdoc />
    public int Count => _entries.Count;
    /// <inheritdoc />
    public bool ContainsKey(INodeComponent key) => _entries.ContainsKey(key);
    /// <inheritdoc />
    public bool TryGetValue(INodeComponent key, out object? value) => _entries.TryGetValue(key, out value);
    /// <inheritdoc />
    public IEnumerator<KeyValuePair<INodeComponent, object?>> GetEnumerator() => _entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

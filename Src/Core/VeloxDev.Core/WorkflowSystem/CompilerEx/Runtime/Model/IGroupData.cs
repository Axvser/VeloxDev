using System.Collections;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// The group-data contract (non-generic): a multi-input join reads each upstream node's output from
/// <see cref="ITaskContext.Data"/>. Key = the source Node (reference identity), Value = that node's output
/// for this run. Consumers read it via <c>context.Data is IGroupData g</c>, using
/// <see cref="IReadOnlyDictionary{TKey,TValue}.TryGetValue"/> / the indexer /
/// <see cref="IReadOnlyDictionary{TKey,TValue}.Keys"/>; unregistered upstreams (branch not executed / skipped)
/// are absent from the dictionary and TryGetValue returns false.
/// </summary>
public interface IGroupData : IReadOnlyDictionary<INodeComponent, object?>
{
}

using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>The chained payload and the output registry used by join points.</summary>
public interface IDataflowContext
{
    /// <summary>Registers a node's output for this run (a failed drive registers <see langword="null"/>).</summary>
    void RegisterOutput(INodeComponent node, object? value);

    /// <summary>Clears the output registry at the start of each run.</summary>
    void ResetOutputs();

    /// <summary>Collects the outputs of a group of input nodes into a read-only dictionary.</summary>
    IReadOnlyDictionary<INodeComponent, object?> CollectGroupedInputs(IEnumerable<INodeComponent> inputNodes);
}

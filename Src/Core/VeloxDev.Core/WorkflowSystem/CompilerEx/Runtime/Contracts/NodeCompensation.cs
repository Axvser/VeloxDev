using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>One node the run drove before it ended, and what it produced.</summary>
/// <param name="Node">The node that ran.</param>
/// <param name="Output">What it returned, as it was registered for downstream nodes; <see langword="null"/> when the drive failed.</param>
/// <param name="Order">The node's compile order, or <c>-1</c> when it has none.</param>
public readonly record struct NodeCompensation(
    INodeComponent Node,
    object? Output,
    int Order);

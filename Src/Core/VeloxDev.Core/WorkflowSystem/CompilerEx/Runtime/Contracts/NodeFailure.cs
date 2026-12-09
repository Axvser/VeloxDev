using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>One node's failure, as the retry policy sees it.</summary>
/// <param name="Node">The node that failed.</param>
/// <param name="Error">What it threw.</param>
/// <param name="RetryNumber">Which retry this decision is about — <c>1</c> for the first.</param>
/// <param name="Elapsed">How long the failed attempt took.</param>
public readonly record struct NodeFailure(
    INodeComponent Node,
    Exception Error,
    int RetryNumber,
    TimeSpan Elapsed);

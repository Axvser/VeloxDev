using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// One failure, as a record rather than a log line. The point is the fields: which node, which phase, what
/// exception, on which pass.
/// </summary>
/// <param name="Phase">Where it came from.</param>
/// <param name="Node">The node involved, or <c>null</c> for a run-level failure.</param>
/// <param name="Message">The message the engine recorded.</param>
/// <param name="Error">The exception, when there was one.</param>
/// <param name="Attempt">The run's attempt number, as in <see cref="ITaskContext.Attempt"/>.</param>
/// <param name="Order">The node's compile order, or <c>-1</c> when it has none.</param>
/// <param name="Level">
/// <see cref="ExecutionReportLevel.Error"/> unless a node reported a warning. Everything the engine records on its
/// own is an error.
/// </param>
public readonly record struct ExecutionError(
    ExecutionFailurePhase Phase,
    INodeComponent? Node,
    string Message,
    Exception? Error,
    int Attempt,
    int Order,
    ExecutionReportLevel Level = ExecutionReportLevel.Error);

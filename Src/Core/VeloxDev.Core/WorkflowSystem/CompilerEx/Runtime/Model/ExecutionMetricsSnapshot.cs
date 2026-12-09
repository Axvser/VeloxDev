using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>An immutable reading of an <see cref="ExecutionMetrics"/> collector.</summary>
/// <param name="RunsStarted">How many runs began.</param>
/// <param name="RunsEnded">How many runs ended.</param>
/// <param name="BranchesStarted">How many fan-out branches began.</param>
/// <param name="NodesStarted">How many node drives began.</param>
/// <param name="NodesSucceeded">How many drives succeeded.</param>
/// <param name="NodesFailed">How many drives failed, including attempts that were later retried.</param>
/// <param name="NodesRetried">How many failed drives were retried.</param>
/// <param name="ActiveNodes">Drives started but not yet finished.</param>
/// <param name="AverageNodeElapsed">Mean time reported by successful and failed drives.</param>
/// <param name="MinNodeElapsed">Shortest reported drive.</param>
/// <param name="MaxNodeElapsed">Longest reported drive.</param>
/// <param name="MaxAttempt">Highest pass number seen.</param>
/// <param name="LastOutcome">The outcome read at the last <see cref="ExecutionObservationKind.RunEnded"/>.</param>
/// <param name="FailuresByPhase">Failure counts by phase; observations only describe the node phase.</param>
public sealed record ExecutionMetricsSnapshot(
    long RunsStarted,
    long RunsEnded,
    long BranchesStarted,
    long NodesStarted,
    long NodesSucceeded,
    long NodesFailed,
    long NodesRetried,
    long ActiveNodes,
    TimeSpan AverageNodeElapsed,
    TimeSpan MinNodeElapsed,
    TimeSpan MaxNodeElapsed,
    int MaxAttempt,
    RunOutcome LastOutcome,
    IReadOnlyDictionary<ExecutionFailurePhase, int> FailuresByPhase);

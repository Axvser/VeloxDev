using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>The observable result of driving one node.</summary>
/// <param name="Value">The node output, or <see langword="null"/> when the drive produced none.</param>
/// <param name="ReportedLevel">The severity the node reported, when it reported one.</param>
/// <param name="TimedOut">Whether the drive hit its timeout.</param>
/// <param name="Error">The failure that stopped the drive, if any.</param>
public readonly record struct NodeDriveResult(
    object? Value,
    ExecutionReportLevel? ReportedLevel,
    bool TimedOut,
    Exception? Error)
{
    /// <summary>
    /// The transaction the drive ran in, when the host enabled two-phase commits; <see langword="null"/> otherwise.
    /// </summary>
    /// <remarks>
    /// Set on both a clean drive and a rolled-back one. The executor copies it into the node's execution and
    /// compensation records so a compensator can reverse a post-commit effect.
    /// </remarks>
    public string? TransactionId { get; init; }
}

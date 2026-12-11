using System;
using System.Collections.Generic;
using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// One transaction as written to an <see cref="ITransactionStore"/>: its identity, write-ahead state, enlisted
/// resources, and — once committed — the replayable node output.
/// </summary>
/// <remarks>
/// The record holds stable strings and numbers only: no node, slot or helper reference. <see cref="State"/> is the
/// durable decision point, and <see cref="Result"/> is meaningful only when <see cref="HasResult"/> is true.
/// </remarks>
[Archivable]
public sealed class TransactionRecord
{
    /// <summary>The record format this build reads and writes.</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>The record format this record was written with.</summary>
    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary>The attempt's unique id.</summary>
    public string TransactionId { get; set; } = "";

    /// <summary>The run the transaction belongs to.</summary>
    public string RunId { get; set; } = "";

    /// <summary>The stable drive key shared by every attempt, <c>RunId:Order:Iteration:PassEpoch</c>.</summary>
    public string IdempotencyKey { get; set; } = "";

    /// <summary>The node's stable checkpoint key.</summary>
    public string NodeKey { get; set; } = "";

    /// <summary>The plan drive order.</summary>
    public int Order { get; set; }

    /// <summary>The innermost loop region path key, or an empty string outside every loop.</summary>
    public string RegionPath { get; set; } = "";

    /// <summary>The region iteration at drive time.</summary>
    public int Iteration { get; set; }

    /// <summary>The redirect pass the drive belongs to.</summary>
    public int PassEpoch { get; set; }

    /// <summary>The write-ahead state.</summary>
    public TransactionState State { get; set; }

    /// <summary>The resources enlisted in this attempt, in enlistment order.</summary>
    public List<TransactionResourceRecord> Resources { get; set; } = [];

    /// <summary>The node output to replay when committed.</summary>
    public object? Result { get; set; }

    /// <summary>Whether <see cref="Result"/> is meaningful.</summary>
    public bool HasResult { get; set; }

    /// <summary>The failure or timeout reason, when the transaction did not finish cleanly.</summary>
    public string? Diagnostic { get; set; }

    /// <summary>When the record was first written, in UTC.</summary>
    public DateTime CreatedUtc { get; set; }

    /// <summary>When the record was last written, in UTC.</summary>
    public DateTime UpdatedUtc { get; set; }

    /// <summary>The attempt ordinal for this idempotency key, starting at one.</summary>
    public int Attempt { get; set; }
}

/// <summary>One enlisted resource as stored in a <see cref="TransactionRecord"/>.</summary>
[Archivable]
public sealed class TransactionResourceRecord
{
    /// <summary>The resource's stable id within the transaction.</summary>
    public string ResourceId { get; set; } = "";

    /// <summary>The resource's position in enlistment order, which is also its prepare and commit order.</summary>
    public int PrepareOrder { get; set; }
}

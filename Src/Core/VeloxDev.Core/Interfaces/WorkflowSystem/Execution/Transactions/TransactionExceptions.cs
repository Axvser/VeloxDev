using System;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>The base type for failures reported by the transaction coordinator.</summary>
public class TransactionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The failure reason.</param>
    /// <param name="innerException">The underlying failure, if any.</param>
    public TransactionException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A resource failed (or timed out) while preparing; the prepared subset has already been rolled back.
/// </summary>
/// <remarks>
/// No commit decision was written, so the node drive failed cleanly: the normal retry policy may retry it as a new
/// attempt with a new transaction id.
/// </remarks>
public sealed class TransactionPrepareException : TransactionException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The failure reason.</param>
    /// <param name="innerException">The underlying prepare failure, if any.</param>
    public TransactionPrepareException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>A resource failed (or timed out) after the durable commit decision was written.</summary>
/// <remarks>
/// The record stays in <see cref="TransactionState.Committing"/>; recovery retries the commit. The node is never
/// retried and the transaction is never rolled back, because either would duplicate an external effect.
/// </remarks>
public sealed class TransactionCommitException : TransactionException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="decisionRecorded">Whether the durable commit decision was already written.</param>
    /// <param name="message">The failure reason.</param>
    /// <param name="innerException">The underlying commit failure, if any.</param>
    public TransactionCommitException(bool decisionRecorded, string message, Exception? innerException = null)
        : base(message, innerException)
        => DecisionRecorded = decisionRecorded;

    /// <summary>Whether the record already reached the durable commit decision.</summary>
    public bool DecisionRecorded { get; }
}

/// <summary>A rollback was requested for a transaction whose commit decision is already durable.</summary>
/// <remarks>Only a compensator can reverse an effect after the decision; the coordinator refuses to roll it back.</remarks>
public sealed class TransactionDecisionRecordedException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The refusal reason.</param>
    public TransactionDecisionRecordedException(string message)
        : base(message)
    {
    }
}

/// <summary>A run's recovery could not proceed, so the run must not start.</summary>
/// <remarks>
/// Raised when the recovery lease is held by another process, or when a record names an enlisted resource this host
/// cannot reconstruct. Continuing would drive effects a different actor may already be finishing.
/// </remarks>
public class TransactionRecoveryException : TransactionException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The refusal reason.</param>
    /// <param name="innerException">The underlying failure, if any.</param>
    public TransactionRecoveryException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>The run's recovery lease is held by another caller.</summary>
/// <remarks>Recovery refuses to run concurrently with another process; the run does not start.</remarks>
public sealed class TransactionRecoveryLeaseException : TransactionRecoveryException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The refusal reason.</param>
    public TransactionRecoveryLeaseException(string message)
        : base(message)
    {
    }
}

using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Reports a runtime log, warning or error from a node.</summary>
public readonly struct RuntimeReportSignal : IEngineSignalSource
{
    /// <summary>Creates the signal.</summary>
    /// <param name="level">The report level.</param>
    /// <param name="message">The message.</param>
    /// <param name="exception">The original exception, when known.</param>
    /// <param name="reportToSink">
    /// Whether the engine should hand the report to <c>IExecutionErrorSink</c>; the synchronous
    /// <c>Error</c>/<c>Warn</c> convenience methods leave it <see langword="false"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
    public RuntimeReportSignal(
        RuntimeReportLevel level,
        string message,
        Exception? exception = null,
        bool reportToSink = false)
    {
        Level = level;
        Message = message ?? throw new ArgumentNullException(nameof(message));
        Exception = exception;
        ReportToSink = reportToSink;
    }

    /// <summary>The report level.</summary>
    public RuntimeReportLevel Level { get; }

    /// <summary>The message.</summary>
    public string Message { get; }

    /// <summary>The original exception, when known.</summary>
    public Exception? Exception { get; }

    /// <summary>Whether the engine should hand the report to the error sink.</summary>
    public bool ReportToSink { get; }

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.RuntimeReport;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.ComponentToEngine;
}
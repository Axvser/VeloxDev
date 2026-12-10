using System;
using System.Collections.Generic;

namespace VeloxDev.Cli.Protocol;

/// <summary>The severity of a plugin diagnostic.</summary>
public enum CliDiagnosticSeverity
{
    /// <summary>Informational detail.</summary>
    Information = 0,

    /// <summary>A degraded but usable state.</summary>
    Warning = 1,

    /// <summary>A failure the host should surface.</summary>
    Error = 2,
}

/// <summary>A plugin-authored diagnostic that the host reports through its own diagnostics surface.</summary>
/// <remarks>
/// Use <see cref="ICliHostContext.Report"/> instead of throwing when a plugin can continue in a degraded state.
/// The CLI keeps the diagnostic on the plugin record so <c>GetHostDiagnostics</c> shows it next to the plugin.
/// </remarks>
public sealed class CliDiagnostic
{
    /// <summary>Creates a diagnostic.</summary>
    /// <param name="code">A stable code such as <c>plugin.optional-dependency-missing</c>.</param>
    /// <param name="severity">How serious the condition is.</param>
    /// <param name="message">The human-readable message.</param>
    /// <param name="data">Optional structured data; values must be JSON-serializable.</param>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> or <paramref name="message"/> is <see langword="null"/>.</exception>
    public CliDiagnostic(
        string code,
        CliDiagnosticSeverity severity,
        string message,
        IReadOnlyDictionary<string, object?>? data = null)
    {
        Code = code ?? throw new ArgumentNullException(nameof(code));
        Severity = severity;
        Message = message ?? throw new ArgumentNullException(nameof(message));
        Data = data;
    }

    /// <summary>The stable diagnostic code.</summary>
    public string Code { get; }

    /// <summary>The severity.</summary>
    public CliDiagnosticSeverity Severity { get; }

    /// <summary>The human-readable message.</summary>
    public string Message { get; }

    /// <summary>Optional structured data.</summary>
    public IReadOnlyDictionary<string, object?>? Data { get; }
}

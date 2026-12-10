using System;
using System.Collections.Generic;

namespace VeloxDev.Cli.Protocol;

/// <summary>The severity of a plugin log line.</summary>
public enum CliLogLevel
{
    /// <summary>Verbose host diagnostics.</summary>
    Trace = 0,

    /// <summary>Debug detail.</summary>
    Debug = 1,

    /// <summary>Normal operation.</summary>
    Information = 2,

    /// <summary>A recoverable problem.</summary>
    Warning = 3,

    /// <summary>A failure.</summary>
    Error = 4,
}

/// <summary>Writes structured lines into the CLI log without referencing a logging framework.</summary>
/// <remarks>
/// The host attaches the plugin name to every line and honors the host's <c>--log-level</c> and
/// <c>--log-format</c> settings. The fields dictionary is serialized as JSON properties in JSON mode.
/// Do not log secrets: the CLI does not filter field values.
/// </remarks>
public interface ICliLogger
{
    /// <summary>Writes one line when <paramref name="level"/> is at or above the configured minimum.</summary>
    /// <param name="level">The severity.</param>
    /// <param name="eventName">A stable, dotted event name such as <c>plugin.startup</c>.</param>
    /// <param name="message">The human-readable message.</param>
    /// <param name="fields">Optional structured fields; values must be JSON-serializable.</param>
    void Write(
        CliLogLevel level,
        string eventName,
        string message,
        IReadOnlyDictionary<string, object?>? fields = null);
}

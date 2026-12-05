using System.Diagnostics;
using System.Globalization;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>
/// Adds the active span/trace ids to a log line. It is a plain <see cref="ILogWriter"/> and is never attached automatically:
/// changing a log's shape is host policy, not telemetry policy.
/// </summary>
public sealed class TelemetryLogWriter : ILogWriter
{
    private readonly ILogWriter _inner;

    public TelemetryLogWriter(ILogWriter inner) => _inner = inner;

    /// <inheritdoc />
    public void Write(string line)
    {
        var activity = Activity.Current;
        if (activity is null)
        {
            _inner.Write(line);
            return;
        }

        var prefix = string.Format(
            CultureInfo.InvariantCulture,
            "trace_id={0} span_id={1} ",
            activity.TraceId,
            activity.SpanId);
        _inner.Write(prefix + line);
    }
}

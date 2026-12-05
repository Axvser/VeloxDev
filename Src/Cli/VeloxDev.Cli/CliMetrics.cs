using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace VeloxDev.Cli;

/// <summary>
/// Per-process counters for the MCP surface. The registry is lock-free: tool calls arrive from transport threads,
/// and rendering Prometheus text must never block a call.
/// </summary>
internal sealed class CliMetrics
{
    private readonly ConcurrentDictionary<string, ToolCounters> _tools = new(StringComparer.Ordinal);
    private long _runsStarted;
    private long _runsCompleted;
    private int _activeRuns;

    /// <summary>Records one completed tool call. Failures also count toward the tool's total.</summary>
    public void ToolCalled(string tool, double durationMs, bool ok)
    {
        var counters = _tools.GetOrAdd(tool, _ => new ToolCounters());
        Interlocked.Increment(ref counters.Count);
        Interlocked.Add(ref counters.Ticks, (long)(durationMs * 10_000));
        if (!ok) Interlocked.Increment(ref counters.Failures);
    }

    /// <summary>Marks an execution run as started.</summary>
    public void RunStarted()
    {
        Interlocked.Increment(ref _runsStarted);
        Interlocked.Increment(ref _activeRuns);
    }

    /// <summary>Marks an execution run as finished, whether it succeeded or not.</summary>
    public void RunCompleted()
    {
        Interlocked.Increment(ref _runsCompleted);
        Interlocked.Decrement(ref _activeRuns);
    }

    /// <summary>The metrics as a JSON-shaped object, used by the <c>GetMetrics</c> tool.</summary>
    public object Snapshot() => new
    {
        status = "ok",
        runs = new
        {
            active = Math.Max(0, Volatile.Read(ref _activeRuns)),
            started = Interlocked.Read(ref _runsStarted),
            completed = Interlocked.Read(ref _runsCompleted),
        },
        tools = _tools
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new
            {
                name = pair.Key,
                count = Interlocked.Read(ref pair.Value.Count),
                failures = Interlocked.Read(ref pair.Value.Failures),
                durationMs = Math.Round(Interlocked.Read(ref pair.Value.Ticks) / 10_000.0, 3),
            })
            .ToArray(),
    };

    /// <summary>Prometheus text exposition for <c>GET /metrics</c>.</summary>
    public string RenderPrometheus()
    {
        var builder = new StringBuilder();
        builder.AppendLine("# HELP veloxdev_tool_calls_total Tool calls, by name.");
        builder.AppendLine("# TYPE veloxdev_tool_calls_total counter");
        foreach (var pair in _tools.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var label = Escape(pair.Key);
            builder.AppendLine(CultureInfo.InvariantCulture, $"veloxdev_tool_calls_total{{tool=\"{label}\"}} {Interlocked.Read(ref pair.Value.Count)}");
        }

        builder.AppendLine("# HELP veloxdev_tool_failures_total Failed tool calls, by name.");
        builder.AppendLine("# TYPE veloxdev_tool_failures_total counter");
        foreach (var pair in _tools.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var label = Escape(pair.Key);
            builder.AppendLine(CultureInfo.InvariantCulture, $"veloxdev_tool_failures_total{{tool=\"{label}\"}} {Interlocked.Read(ref pair.Value.Failures)}");
        }

        builder.AppendLine("# HELP veloxdev_tool_duration_seconds_total Cumulative tool duration, by name.");
        builder.AppendLine("# TYPE veloxdev_tool_duration_seconds_total counter");
        foreach (var pair in _tools.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var label = Escape(pair.Key);
            var seconds = (Interlocked.Read(ref pair.Value.Ticks) / 10_000.0 / 1000.0).ToString("0.######", CultureInfo.InvariantCulture);
            builder.AppendLine(CultureInfo.InvariantCulture, $"veloxdev_tool_duration_seconds_total{{tool=\"{label}\"}} {seconds}");
        }

        builder.AppendLine("# HELP veloxdev_runs_active Execution runs in flight.");
        builder.AppendLine("# TYPE veloxdev_runs_active gauge");
        builder.AppendLine(CultureInfo.InvariantCulture, $"veloxdev_runs_active {Math.Max(0, Volatile.Read(ref _activeRuns))}");

        builder.AppendLine("# HELP veloxdev_runs_started_total Execution runs started.");
        builder.AppendLine("# TYPE veloxdev_runs_started_total counter");
        builder.AppendLine(CultureInfo.InvariantCulture, $"veloxdev_runs_started_total {Interlocked.Read(ref _runsStarted)}");

        builder.AppendLine("# HELP veloxdev_runs_completed_total Execution runs finished.");
        builder.AppendLine("# TYPE veloxdev_runs_completed_total counter");
        builder.AppendLine(CultureInfo.InvariantCulture, $"veloxdev_runs_completed_total {Interlocked.Read(ref _runsCompleted)}");

        return builder.ToString();
    }

    // Prometheus label values escape backslash, quote and newline. Tool names are identifiers today, but the
    // registry accepts any name a plugin or future tool may register.
    private static string Escape(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private sealed class ToolCounters
    {
        public long Count;
        public long Failures;

        // Ten-thousandths of a millisecond: integer counters need no lock and keep three decimal places.
        public long Ticks;
    }
}

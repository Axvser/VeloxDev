using System.Text.Json;

namespace VeloxDev.Cli;

/// <summary>How much the CLI writes to standard error.</summary>
internal enum CliLogLevel
{
    Trace,
    Debug,
    Info,
    Warn,
    Error,
}

/// <summary>
/// The CLI's own structured logger. Standard output is the MCP protocol in stdio mode, so every line goes to
/// standard error. JSON mode writes one object per line with a timestamp, level, event and the caller's fields.
/// </summary>
internal static class CliLog
{
    private static readonly object Gate = new();
    private static CliLogLevel _minimum = CliLogLevel.Warn;
    private static bool _json;

    /// <summary>Applies <c>--log-level</c> / <c>--log-format</c>.</summary>
    public static void Configure(CliLogLevel minimum, bool json)
    {
        _minimum = minimum;
        _json = json;
    }

    public static void Trace(string @event, string message, params (string Key, object? Value)[] fields)
        => Write(CliLogLevel.Trace, @event, message, fields);

    public static void Debug(string @event, string message, params (string Key, object? Value)[] fields)
        => Write(CliLogLevel.Debug, @event, message, fields);

    public static void Info(string @event, string message, params (string Key, object? Value)[] fields)
        => Write(CliLogLevel.Info, @event, message, fields);

    public static void Warn(string @event, string message, params (string Key, object? Value)[] fields)
        => Write(CliLogLevel.Warn, @event, message, fields);

    public static void Error(string @event, string message, params (string Key, object? Value)[] fields)
        => Write(CliLogLevel.Error, @event, message, fields);

    /// <summary>
    /// Writes one line when <paramref name="level"/> is at or above the configured minimum. Never pass a secret:
    /// the bearer token and certificate passwords must not reach this method.
    /// </summary>
    public static void Write(
        CliLogLevel level, string @event, string message, params (string Key, object? Value)[] fields)
    {
        if (level < _minimum) return;

        lock (Gate)
        {
            if (!_json)
            {
                Console.Error.WriteLine(
                    $"veloxdev: {LevelName(level)}: {@event}: {message}");
                return;
            }

            var record = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ts"] = DateTimeOffset.UtcNow,
                ["level"] = LevelName(level),
                ["event"] = @event,
            };
            if (message.Length > 0) record["message"] = message;
            foreach (var (key, value) in fields) record[key] = value;
            Console.Error.WriteLine(JsonSerializer.Serialize(record));
        }
    }

    private static string LevelName(CliLogLevel level) => level switch
    {
        CliLogLevel.Trace => "trace",
        CliLogLevel.Debug => "debug",
        CliLogLevel.Info => "info",
        CliLogLevel.Warn => "warn",
        CliLogLevel.Error => "error",
        _ => "warn",
    };
}

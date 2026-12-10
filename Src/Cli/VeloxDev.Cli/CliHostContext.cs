using System;
using System.Collections.Generic;
using System.Threading;
using VeloxDev.Cli.Protocol;
using ProtocolLogLevel = VeloxDev.Cli.Protocol.CliLogLevel;

namespace VeloxDev.Cli;

// 每个插件一份上下文，日志行因此能带上插件名。GetService 读的是本会话的插件 provider。
internal sealed class CliHostContext(
    string plugin,
    string archivePath,
    string? workspace,
    bool executionEnabled,
    CliHostCapabilities capabilities,
    ICliTaskContext? task,
    string? stateDirectory,
    IServiceProvider? provider,
    List<CliDiagnostic> diagnostics,
    CancellationToken stopping)
    : ICliHostContext
{
    private readonly List<CliDiagnostic> _diagnostics = diagnostics;

    public string ArchivePath { get; } = archivePath;

    public string? Workspace { get; } = workspace;

    public bool ExecutionEnabled { get; } = executionEnabled;

    public CliHostCapabilities Capabilities { get; } = capabilities;

    public ICliTaskContext? Task { get; } = task;

    public string? StateDirectory { get; } = stateDirectory;

    public CancellationToken Stopping { get; } = stopping;

    public ICliLogger Logger { get; } = new CliLogger(plugin);

    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return provider?.GetService(serviceType);
    }

    public void Log(string message)
        => Logger.Write(ProtocolLogLevel.Information, "plugin.log", message);

    public void Report(CliDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        lock (_diagnostics) _diagnostics.Add(diagnostic);

        var level = diagnostic.Severity switch
        {
            CliDiagnosticSeverity.Error => ProtocolLogLevel.Error,
            CliDiagnosticSeverity.Warning => ProtocolLogLevel.Warning,
            _ => ProtocolLogLevel.Information,
        };
        Logger.Write(level, diagnostic.Code, diagnostic.Message, diagnostic.Data);
    }
}

internal sealed class CliLogger(string plugin) : ICliLogger
{
    public void Write(
        ProtocolLogLevel level,
        string eventName,
        string message,
        IReadOnlyDictionary<string, object?>? fields = null)
    {
        var mapped = level switch
        {
            ProtocolLogLevel.Trace => CliLogLevel.Trace,
            ProtocolLogLevel.Debug => CliLogLevel.Debug,
            ProtocolLogLevel.Warning => CliLogLevel.Warn,
            ProtocolLogLevel.Error => CliLogLevel.Error,
            _ => CliLogLevel.Info,
        };

        var values = new List<(string Key, object? Value)>();
        if (fields is not null)
        {
            foreach (var pair in fields) values.Add((pair.Key, pair.Value));
        }
        values.Add(("plugin", plugin));

        CliLog.Write(mapped, eventName ?? "plugin.log", message ?? string.Empty, values.ToArray());
    }
}

using VeloxDev.Cli.Protocol;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

// 每个插件一份上下文，日志行因此能带上插件名。GetService 读的是已 attach 的进程 root。
internal sealed class CliHostContext(string plugin, string archivePath, string? workspace, bool executionEnabled)
    : ICliHostContext
{
    public string ArchivePath { get; } = archivePath;

    public string? Workspace { get; } = workspace;

    public bool ExecutionEnabled { get; } = executionEnabled;

    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return WorkflowServices.Root?.GetService(serviceType);
    }

    public void Log(string message)
        => CliLog.Info("plugin.log", message, ("plugin", plugin));
}

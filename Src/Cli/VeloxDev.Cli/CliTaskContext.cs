using VeloxDev.Cli.Protocol;

namespace VeloxDev.Cli;

// 任务 worker 里唯一的任务事实来源；路径全部来自 TaskDirectory，插件只通过 Protocol 看到它。
internal sealed class CliTaskContext(
    string taskId,
    string taskDirectory,
    string sourceDirectory,
    string runtimeDirectory,
    string runsDirectory,
    string checkpointsDirectory,
    string stateDirectory,
    string? description) : ICliTaskContext
{
    public string TaskId { get; } = taskId;

    public string TaskDirectory { get; } = taskDirectory;

    public string SourceDirectory { get; } = sourceDirectory;

    public string RuntimeDirectory { get; } = runtimeDirectory;

    public string RunsDirectory { get; } = runsDirectory;

    public string CheckpointsDirectory { get; } = checkpointsDirectory;

    public string StateDirectory { get; } = stateDirectory;

    public string? Description { get; } = description;
}

namespace VeloxDev.Cli.Protocol;

/// <summary>The task whose worker is running the plugin.</summary>
/// <remarks>
/// <para>
/// This context is available only when <see cref="CliHostCapabilities.TaskMode"/> is set. Paths follow the task
/// layout: <see cref="SourceDirectory"/> and <see cref="RuntimeDirectory"/> are read-only inputs,
/// <see cref="RunsDirectory"/> and <see cref="CheckpointsDirectory"/> are host-owned outputs, and
/// <see cref="StateDirectory"/> is the writable root for plugin state.
/// </para>
/// <para>
/// A plugin should write under <see cref="ICliHostContext.StateDirectory"/>, which is this task's
/// <see cref="StateDirectory"/> with the plugin name appended. Writing into <see cref="SourceDirectory"/> changes
/// what the next open loads, and writing into <see cref="RuntimeDirectory"/> is lost with the snapshot.
/// </para>
/// </remarks>
public interface ICliTaskContext
{
    /// <summary>The task's validated UUIDv7.</summary>
    string TaskId { get; }

    /// <summary>The full task directory.</summary>
    string TaskDirectory { get; }

    /// <summary>The canonical, never-loaded <c>source/</c> directory.</summary>
    string SourceDirectory { get; }

    /// <summary>The disposable runtime snapshot loaded by this worker.</summary>
    string RuntimeDirectory { get; }

    /// <summary>The task's run and worker-state directory.</summary>
    string RunsDirectory { get; }

    /// <summary>The task's checkpoint directory.</summary>
    string CheckpointsDirectory { get; }

    /// <summary>The task's writable state root.</summary>
    string StateDirectory { get; }

    /// <summary>The task description, or <see langword="null"/> when the metadata has none.</summary>
    string? Description { get; }
}

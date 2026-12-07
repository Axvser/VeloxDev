namespace VeloxDev.Cli.Sandbox;

/// <summary>Linux cgroup v2 and macOS rlimit backend.</summary>
/// <remarks>
/// The worker applies its own rlimits before loading task code. On Linux the parent additionally tries a
/// delegated cgroup v2 directory for hard memory/CPU/PID limits; when the host does not delegate one, the
/// worker still has timeouts, process-tree kill and its own rlimits.
/// </remarks>
public sealed class UnixSandbox : IWorkerSandbox
{
    /// <inheritdoc />
    public SandboxKind Kind => SandboxKind.Native;

    /// <inheritdoc />
    public Task<IWorkerSandboxProcess> StartAsync(WorkerStartRequest request, CancellationToken ct)
    {
        var process = WorkerProcessStarter.Start(request);
        var cgroup = OperatingSystem.IsLinux()
            ? LinuxCgroup.TryCreate(request.Limits, process.Id)
            : null;

        var description = cgroup is not null
            ? "native (cgroup v2 + rlimits)"
            : OperatingSystem.IsMacOS()
                ? "native (rlimits; no cgroup on macOS)"
                : "native (rlimits; cgroup delegation unavailable)";

        return Task.FromResult<IWorkerSandboxProcess>(new WorkerSandboxProcess(
            process,
            Kind,
            request.ControlPort,
            description,
            cgroup is null ? null : () => { cgroup.Dispose(); return ValueTask.CompletedTask; }));
    }
}

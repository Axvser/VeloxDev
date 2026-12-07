namespace VeloxDev.Cli.Sandbox;

/// <summary>The fallback backend: no OS limits, only timeouts and process-tree kills.</summary>
public sealed class BestEffortSandbox : IWorkerSandbox
{
    /// <inheritdoc />
    public SandboxKind Kind => SandboxKind.BestEffort;

    /// <inheritdoc />
    public Task<IWorkerSandboxProcess> StartAsync(WorkerStartRequest request, CancellationToken ct)
    {
        var process = WorkerProcessStarter.Start(request);
        return Task.FromResult<IWorkerSandboxProcess>(new WorkerSandboxProcess(
            process, Kind, request.ControlPort, "best-effort (timeouts and tree kill only)"));
    }
}

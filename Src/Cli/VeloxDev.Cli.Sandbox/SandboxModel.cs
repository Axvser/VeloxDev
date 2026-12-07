namespace VeloxDev.Cli.Sandbox;

/// <summary>Which isolation backend a worker uses.</summary>
public enum SandboxKind
{
    /// <summary>Pick the strongest backend available on this host.</summary>
    Auto,
    /// <summary>Windows Job Objects.</summary>
    WindowsJob,
    /// <summary>Linux cgroups or macOS rlimits.</summary>
    Native,
    /// <summary>One Linux container per worker.</summary>
    Docker,
    /// <summary>No OS-level limits; only timeouts and process-tree kills.</summary>
    BestEffort,
}

/// <summary>Hard limits applied to one worker process tree.</summary>
public sealed record ResourceLimits(
    int? MemoryMb = null,
    int? CpuPercent = null,
    int? MaxProcesses = null,
    int? MaxOpenFiles = null)
{
    /// <summary>Limits used when the host did not configure any.</summary>
    public static ResourceLimits None { get; } = new();
}

/// <summary>Everything needed to start one isolated worker.</summary>
public sealed record WorkerStartRequest(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string> ContainerArguments,
    string WorkingDirectory,
    string TaskDirectory,
    IReadOnlyDictionary<string, string?> Environment,
    ResourceLimits Limits,
    int ControlPort,
    int ContainerControlPort,
    string ControlToken,
    string? DockerImage = null);

/// <summary>A started worker process plus the backend that owns its limits.</summary>
public interface IWorkerSandboxProcess : IAsyncDisposable
{
    /// <summary>The worker process (or the Docker client process in Docker mode).</summary>
    System.Diagnostics.Process Process { get; }

    /// <summary>The backend that started it.</summary>
    SandboxKind Kind { get; }

    /// <summary>The host port the router should connect to.</summary>
    int ControlPort { get; }

    /// <summary>A human-readable backend description for diagnostics.</summary>
    string Description { get; }
}

/// <summary>Starts a worker under one isolation backend.</summary>
public interface IWorkerSandbox
{
    /// <summary>The backend this instance implements.</summary>
    SandboxKind Kind { get; }

    /// <summary>Starts the worker and applies the limits.</summary>
    Task<IWorkerSandboxProcess> StartAsync(WorkerStartRequest request, CancellationToken ct);
}

/// <summary>Creates the backend selected by the host and reports what is available.</summary>
public static class SandboxFactory
{
    /// <summary>Starts a worker with the requested backend.</summary>
    public static IWorkerSandbox Create(SandboxKind kind)
        => kind switch
        {
            SandboxKind.WindowsJob when OperatingSystem.IsWindows() => new WindowsJobObjectSandbox(),
            SandboxKind.Docker => new DockerSandbox(),
            SandboxKind.BestEffort => new BestEffortSandbox(),
            SandboxKind.Native or SandboxKind.Auto => OperatingSystem.IsWindows()
                ? new WindowsJobObjectSandbox()
                : new UnixSandbox(),
            _ => new BestEffortSandbox(),
        };

    /// <summary>Describes the strongest backend available on this host.</summary>
    public static SandboxKind Detect()
    {
        if (OperatingSystem.IsWindows()) return SandboxKind.WindowsJob;
        if (OperatingSystem.IsLinux() && LinuxCgroup.IsAvailable()) return SandboxKind.Native;
        return SandboxKind.Native;
    }
}

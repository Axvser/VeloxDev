namespace VeloxDev.Cli.Sandbox;

/// <summary>Runs one worker in a Linux container with Docker's own limits.</summary>
/// <remarks>
/// The container mounts only the task directory. The control channel is a loopback TCP port published to
/// <c>127.0.0.1</c>; Docker therefore needs a bridge network. This is a strong filesystem and resource boundary,
/// but it is not a network boundary — use <c>--network none</c> only with a non-TCP control channel, which this
/// backend does not implement yet.
/// </remarks>
public sealed class DockerSandbox : IWorkerSandbox
{
    /// <summary>The image used when the host does not name one.</summary>
    public const string DefaultImage = "veloxdev-taskworker:local";

    /// <inheritdoc />
    public SandboxKind Kind => SandboxKind.Docker;

    /// <inheritdoc />
    public Task<IWorkerSandboxProcess> StartAsync(WorkerStartRequest request, CancellationToken ct)
    {
        if (request.ControlPort <= 0 || request.ContainerControlPort <= 0)
            throw new ArgumentException("Docker workers need explicit host and container control ports.");

        var image = string.IsNullOrWhiteSpace(request.DockerImage) ? DefaultImage : request.DockerImage;
        var name = $"veloxdev-task-{Guid.NewGuid():N}";
        var containerTask = $"/workspace/tasks/{Path.GetFileName(request.TaskDirectory)}";
        var arguments = new List<string>
        {
            "run", "--rm", "--name", name,
            // --network none is incompatible with a published TCP control port; see the type remarks.
            "--network", "bridge",
            "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges",
            "--read-only",
            "--tmpfs", "/tmp",
            "--mount", $"type=bind,source={request.TaskDirectory},target={containerTask}",
            "-p", $"127.0.0.1:{request.ControlPort}:{request.ContainerControlPort}",
            "-w", containerTask,
            "-e", $"VELOXDEV_TASK_DIR={containerTask}",
            "-e", "HOME=/tmp",
        };

        // A Linux bind mount keeps the host owner; running as another UID would make save/import fail.
        if (PosixIdentity.UserId is { } uid && PosixIdentity.GroupId is { } gid)
        {
            arguments.Add("--user");
            arguments.Add($"{uid}:{gid}");
        }

        if (request.Limits.MemoryMb is { } memoryMb and > 0)
        {
            arguments.Add("--memory");
            arguments.Add($"{memoryMb}m");
            arguments.Add("--memory-swap");
            arguments.Add($"{memoryMb}m");
        }

        if (request.Limits.CpuPercent is { } percent and > 0 and <= 100)
        {
            arguments.Add("--cpus");
            arguments.Add((percent / 100.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (request.Limits.MaxProcesses is { } processes and > 0)
        {
            arguments.Add("--pids-limit");
            arguments.Add(processes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        arguments.Add(image);
        arguments.AddRange(request.ContainerArguments);

        var process = WorkerProcessStarter.Start(request with { ExecutablePath = "docker" }, arguments);
        return Task.FromResult<IWorkerSandboxProcess>(new WorkerSandboxProcess(
            process,
            Kind,
            request.ControlPort,
            $"docker ({image})",
            () => RemoveContainerAsync(name)));
    }

    private static async ValueTask RemoveContainerAsync(string name)
    {
        try
        {
            using var removal = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "docker",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                ArgumentList = { "rm", "-f", name },
            });
            if (removal is null) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await removal.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch { /* the container may already be gone */ }
    }
}

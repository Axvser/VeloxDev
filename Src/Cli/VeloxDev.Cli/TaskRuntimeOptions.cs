using System.Globalization;
using VeloxDev.Cli.Sandbox;

namespace VeloxDev.Cli;

/// <summary>Parsed multi-task router options.</summary>
internal sealed record TaskRuntimeOptions(
    string Workspace,
    CliOptions HostOptions,
    TaskRuntimeSettings Settings,
    IReadOnlyList<string> HostArguments)
{
    private const string SyntheticArchive = "surface-only.json";

    public static TaskRuntimeOptions Parse(string[] args)
    {
        string? workspace = null;
        var sandbox = SandboxKind.Auto;
        string? dockerImage = null;
        var memoryMb = 1024;
        var cpuPercent = 100;
        var maxProcesses = 64;
        var maxOpenFiles = 4096;
        var maxWorkers = 4;
        var idleMinutes = 15;
        var startTimeoutMs = 60_000;
        var callTimeoutMs = 300_000;
        var maxFailures = 3;
        var maxTasks = 10_000;
        var importRoots = new List<string>();
        var hostArguments = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--workspace":
                    workspace = Next(args, ref i);
                    break;
                case "--sandbox":
                    sandbox = ParseSandbox(Next(args, ref i));
                    break;
                case "--docker-image":
                    dockerImage = Next(args, ref i);
                    break;
                case "--task-memory-mb":
                    memoryMb = ReadInt(args, ref i, memoryMb);
                    break;
                case "--task-cpu-percent":
                    cpuPercent = ReadInt(args, ref i, cpuPercent);
                    break;
                case "--task-max-processes":
                    maxProcesses = ReadInt(args, ref i, maxProcesses);
                    break;
                case "--task-max-open-files":
                    maxOpenFiles = ReadInt(args, ref i, maxOpenFiles);
                    break;
                case "--max-task-workers":
                    maxWorkers = ReadInt(args, ref i, maxWorkers);
                    break;
                case "--task-idle-minutes":
                    idleMinutes = ReadInt(args, ref i, idleMinutes);
                    break;
                case "--task-start-timeout-ms":
                    startTimeoutMs = ReadInt(args, ref i, startTimeoutMs);
                    break;
                case "--task-call-timeout-ms":
                    callTimeoutMs = ReadInt(args, ref i, callTimeoutMs);
                    break;
                case "--task-max-failures":
                    maxFailures = ReadInt(args, ref i, maxFailures);
                    break;
                case "--max-tasks":
                    maxTasks = ReadInt(args, ref i, maxTasks);
                    break;
                case "--import-root":
                    var root = Next(args, ref i);
                    if (string.IsNullOrWhiteSpace(root))
                        throw new CliUsageException("--import-root requires a directory.");
                    importRoots.Add(Path.GetFullPath(root));
                    break;
                default:
                    hostArguments.Add(args[i]);
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(workspace))
            throw new CliUsageException("--workspace is required for the multi-task MCP mode.");

        var workerHostArguments = FilterWorkerArguments(hostArguments);
        var hostOptions = CliOptions.Parse(
            [
                "mcp",
                "--archive", SyntheticArchive,
                "--in-process-execution",
                .. hostArguments,
            ]);

        var worker = new TaskWorkerSettings(
            sandbox,
            dockerImage,
            new ResourceLimits(memoryMb, cpuPercent, maxProcesses, maxOpenFiles),
            Math.Max(1, maxWorkers),
            TimeSpan.FromMinutes(Math.Max(1, idleMinutes)),
            TimeSpan.FromMilliseconds(Math.Max(5_000, startTimeoutMs)),
            TimeSpan.FromMilliseconds(Math.Max(1_000, callTimeoutMs)),
            Math.Max(1, maxFailures),
            workerHostArguments);

        return new TaskRuntimeOptions(
            Path.GetFullPath(workspace),
            hostOptions,
            new TaskRuntimeSettings(worker, importRoots, Math.Max(1, maxTasks)),
            hostArguments);
    }

    private static List<string> FilterWorkerArguments(IReadOnlyList<string> arguments)
    {
        var kept = new List<string>();
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument is "--allow-execution" or "--read-only" or "--metrics"
                or "--strict-plugin-versions")
            {
                kept.Add(argument);
                continue;
            }

            if (argument is "--allow-command" or "--allow-tool" or "--deny-tool"
                or "--max-result-chars" or "--log-level" or "--log-format")
            {
                kept.Add(argument);
                if (i + 1 < arguments.Count) kept.Add(arguments[++i]);
                continue;
            }

            // HTTP transport, workspace, archive and config flags are router-only.
        }

        return kept;
    }

    private static SandboxKind ParseSandbox(string? value)
        => (value ?? "auto").Trim().ToLowerInvariant() switch
        {
            "auto" => SandboxKind.Auto,
            "native" => SandboxKind.Native,
            "windows" or "job" => SandboxKind.WindowsJob,
            "docker" => SandboxKind.Docker,
            "best-effort" or "none" => SandboxKind.BestEffort,
            _ => throw new CliUsageException(
                "--sandbox expects auto, native, windows, docker or best-effort."),
        };

    private static string? Next(string[] args, ref int index)
        => ++index < args.Length ? args[index] : null;

    private static int ReadInt(string[] args, ref int index, int fallback)
    {
        var text = Next(args, ref index);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }
}

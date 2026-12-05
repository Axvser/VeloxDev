namespace VeloxDev.Cli;

/// <summary>What the process was asked to do, and with which archive.</summary>
internal sealed class CliOptions
{
    public const string Usage = """
        VeloxDev.Cli — a terminal workflow runner with stdio and HTTP MCP servers.

        Usage:
          veloxdev mcp --archive <graph.json> [options]
          veloxdev mcp --http --archive <graph.json> [options]
          veloxdev run --archive <graph.json> --start <nodeIndex> [options]
          veloxdev init --archive <graph.json> [--manifest <path>] [--root-type <name>] [--force]
          veloxdev --version

        Common options:
          --archive <path>       Workflow document produced by the library's serializer. Required.
          --manifest <path>      Archive manifest. Defaults to <archive>.manifest.json when that file exists.
          --assembly <path>      A dependency assembly to load before the document is read. Repeatable.
          --restore              Explicitly restore the manifest's `packages` from NuGet before loading.
                                 Never implicit; package code is not executed until loaded.
          --restore-source <url> NuGet source for --restore. Repeatable; defaults to nuget.org.
          --verify-package-signatures
                                 Verify every restored .nupkg with `dotnet nuget verify --all` before loading.
                                 The manifest can also set requireSignature on one package.
          --strict-plugin-versions
                                 Refuse to load a plugin whose VeloxDev.Core / Extensions.Agent / Extensions.Execution reference has a
                                 different major version than the host. Default is to load it and warn.
          --single-archive       Serve exactly one document for the life of the process: LoadArchive is
                                 refused, so runtime IDs remain stable. Start a new process per archive.
          --no-assembly-copy     Load dependency DLLs from their source directory instead of a per-process
                                 copy. The default copy keeps the project's build output unlocked.
          --no-run-csv           Do not write execution results to tasks/<task>/runs/<timestamp>.csv.
                                 The CSV export is on by default.
          --root-type <name>     Concrete tree type the document was serialized from, when it was not
                                 TreeDefaultViewModel (e.g. Demo.ViewModels.TreeViewModel). The manifest may
                                 carry the same value as "rootType".
          --allow-execution      Expose the tools that run node business code (mcp mode only).
          --http                 Serve MCP over Streamable HTTP/SSE instead of stdio. Binds 127.0.0.1 only.
          --http-port <n>        HTTP port (default 8787).
          --http-token <token>   Bearer token for HTTP; defaults to VELOXDEV_MCP_TOKEN. Required for --http.
          --in-process-execution DEBUG/CONTROLLED HOST ONLY. Run node code inside the MCP server instead of a
                                 child process. The handle/pause/status tools are available in isolated mode
                                 too; this flag only removes crash isolation. Never use for untrusted nodes.
          --redirect-on-error <index>
                                 Host-level fallback for a node that reports an error but does not implement
                                 IRedirectable: re-run from this upstream node. 0-based ListNodes index.
          --checkpoint-file <path>
                                 Keep run checkpoints in this file instead of memory. Passed to isolated workers
                                 as well as used by in-process execution; a continuation survives the process.
          --log-file <path>      Append every run's log lines to this file. The run result then names it as
                                 logFile instead of relying on the in-memory tail.
          --workspace <dir>      Restrict every file path this process reads or writes (archive, manifest,
                                 assemblies, checkpoint, log, SaveArchive) to this existing directory.
          --max-concurrent-runs <n>
                                 How many isolated worker processes may run at once (default 2; 0 = unlimited).
                                 Excess calls wait for a slot.
          --worker-kill-grace-ms <n>
                                 Extra time after a run's timeout before the server kills the worker (default
                                 5000). Tests and tightly controlled hosts can lower it.
          --force                init only: replace an existing archive/manifest.
          --help, -h             Show this text.
          --version, -v          Print the CLI informational version and exit.

        run options:
          --start <index>        Index of the compile entry node, as listed by ListNodes. Required.
          --node-result          Use the terminal role: compute the node at --start (and its ancestor cone)
                                 instead of running the whole chain from it.
          --output-tree <path>   Write the post-run graph to this path. The result names it as stateFile; the
                                 MCP client can adopt it with LoadArchive after an isolated run.
          --seed <text>          Optional seed payload written to the session's Data.
          --timeout-ms <n>       Optional timeout. Omit to wait for the run to end.

        The archive manifest is a small JSON file:
          {
            "assemblies": [ "lib/MyNodes.dll" ],
            "packages": [
              { "id": "MyCompany.Nodes", "version": "1.2.3", "sha256": "...", "requireSignature": true }
            ],
            "allowExecution": false
          }
        Assembly paths are resolved relative to the manifest and may not escape its directory.
        Loading an assembly runs its code, so both the manifest and --assembly are privileged input.
        """;

    public string Mode { get; private set; } = "mcp";
    public string? Archive { get; private set; }
    public string? Manifest { get; private set; }
    public string? RootType { get; private set; }
    public List<string> Assemblies { get; } = [];
    public List<string> RestoreSources { get; } = [];
    public bool Restore { get; private set; }
    public bool VerifyPackageSignatures { get; private set; }
    public bool StrictPluginVersions { get; private set; }
    public bool SingleArchive { get; private set; }
    public bool NoAssemblyCopy { get; private set; }
    public bool NoRunCsv { get; private set; }
    public bool AllowExecution { get; private set; }
    public bool InProcessExecution { get; private set; }
    public bool Http { get; private set; }
    public int HttpPort { get; private set; } = 8787;
    public string? HttpToken { get; private set; }
    public bool Force { get; private set; }
    public bool NodeResult { get; private set; }
    public string? OutputTree { get; private set; }
    public int? StartNode { get; private set; }
    public string? Seed { get; private set; }
    public int? TimeoutMs { get; private set; }
    public int? RedirectOnError { get; private set; }
    public string? CheckpointFile { get; private set; }
    public string? LogFile { get; private set; }
    public string? Workspace { get; private set; }
    public int MaxConcurrentRuns { get; private set; } = 2;
    public int WorkerKillGraceMs { get; private set; } = 5_000;
    public bool ShowHelp { get; private set; }
    public bool ShowVersion { get; private set; }

    private CliOptions() { }

    /// <summary>Builds the options a worker process uses to load its snapshot; worker mode is internal.</summary>
    internal static CliOptions CreateWorker(
        string archive,
        IReadOnlyList<string> assemblies,
        string? rootType,
        string? checkpointFile,
        string? logFile,
        string? workspace)
    {
        var options = new CliOptions
        {
            Mode = "worker",
            Archive = archive,
            RootType = rootType,
            CheckpointFile = checkpointFile,
            LogFile = logFile,
            Workspace = workspace,
            AllowExecution = true,
            InProcessExecution = true,
        };
        options.Assemblies.AddRange(assemblies);
        return options;
    }

    public static CliOptions Parse(string[] args)
    {
        if (args.Length == 0) return new CliOptions { ShowHelp = true };

        if (args[0] is "--help" or "-h" or "help")
            return new CliOptions { ShowHelp = true };

        if (args[0] is "--version" or "-v" or "version")
            return new CliOptions { ShowVersion = true };

        var mode = args[0];
        if (mode is not ("mcp" or "run" or "init"))
            throw new CliUsageException($"Unknown command '{mode}'. Expected 'mcp', 'run' or 'init'.");

        var options = new CliOptions
        {
            Mode = mode,
            Archive = null,
            Manifest = null,
        };

        for (var i = 1; i < args.Length; i++)
        {
            var raw = args[i];
            var (name, inline) = Split(raw);

            string Value()
            {
                if (inline is not null) return inline;
                if (i + 1 >= args.Length) throw new CliUsageException($"Option '{name}' requires a value.");
                return args[++i];
            }

            switch (name)
            {
                case "--archive":
                    options.Archive = Value();
                    break;
                case "--manifest":
                    options.Manifest = Value();
                    break;
                case "--root-type":
                    options.RootType = Value();
                    break;
                case "--assembly":
                    options.Assemblies.Add(Value());
                    break;
                case "--restore":
                    options.Restore = true;
                    break;
                case "--restore-source":
                    options.RestoreSources.Add(Value());
                    break;
                case "--verify-package-signatures":
                    options.VerifyPackageSignatures = true;
                    break;
                case "--strict-plugin-versions":
                    options.StrictPluginVersions = true;
                    break;
                case "--single-archive":
                    options.SingleArchive = true;
                    break;
                case "--no-assembly-copy":
                    options.NoAssemblyCopy = true;
                    break;
                case "--no-run-csv":
                    options.NoRunCsv = true;
                    break;
                case "--assemblies":
                    foreach (var part in Value().Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        options.Assemblies.Add(part);
                    break;
                case "--allow-execution":
                    options.AllowExecution = true;
                    break;
                case "--http":
                    options.Http = true;
                    break;
                case "--http-port":
                    options.HttpPort = ParseInt(Value(), name);
                    if (options.HttpPort is < 1 or > 65535)
                        throw new CliUsageException("--http-port must be between 1 and 65535.");
                    break;
                case "--http-token":
                    options.HttpToken = Value();
                    break;
                case "--force":
                    options.Force = true;
                    break;
                case "--in-process-execution":
                    options.InProcessExecution = true;
                    break;
                case "--node-result":
                    options.NodeResult = true;
                    break;
                case "--output-tree":
                    options.OutputTree = Value();
                    break;
                case "--start":
                    options.StartNode = ParseInt(Value(), name);
                    break;
                case "--seed":
                    options.Seed = Value();
                    break;
                case "--timeout-ms":
                    options.TimeoutMs = ParseInt(Value(), name);
                    break;
                case "--redirect-on-error":
                    options.RedirectOnError = ParseInt(Value(), name);
                    break;
                case "--checkpoint-file":
                    options.CheckpointFile = Value();
                    break;
                case "--log-file":
                    options.LogFile = Value();
                    break;
                case "--workspace":
                    options.Workspace = Value();
                    break;
                case "--max-concurrent-runs":
                    options.MaxConcurrentRuns = ParseInt(Value(), name);
                    if (options.MaxConcurrentRuns < 0)
                        throw new CliUsageException("--max-concurrent-runs cannot be negative (0 = unlimited).");
                    break;
                case "--worker-kill-grace-ms":
                    options.WorkerKillGraceMs = ParseInt(Value(), name);
                    if (options.WorkerKillGraceMs < 0)
                        throw new CliUsageException("--worker-kill-grace-ms cannot be negative.");
                    break;
                case "--help":
                case "-h":
                    return new CliOptions { ShowHelp = true };
                case "--version":
                case "-v":
                    return new CliOptions { ShowVersion = true };
                default:
                    throw new CliUsageException($"Unknown option '{name}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(options.Archive))
            throw new CliUsageException("--archive is required.");

        if (mode == "run" && options.StartNode is null)
            throw new CliUsageException("--start is required for 'run'.");

        if (mode != "run" && options.StartNode is not null)
            throw new CliUsageException("--start is only valid for 'run'.");

        if (mode != "init" && options.Force)
            throw new CliUsageException("--force is only valid for 'init'.");

        if (mode == "init" && options.Http)
            throw new CliUsageException("--http is only valid for 'mcp'.");

        if (mode == "init" && options.Restore)
            throw new CliUsageException("--restore is only valid for 'mcp' or 'run'.");

        if (options.VerifyPackageSignatures && !options.Restore)
            throw new CliUsageException("--verify-package-signatures requires --restore.");

        if (mode == "init" && options.VerifyPackageSignatures)
            throw new CliUsageException("--verify-package-signatures is only valid for 'mcp' or 'run'.");

        if (mode == "run" && options.Http)
            throw new CliUsageException("--http is only valid for 'mcp'.");

        if (string.IsNullOrWhiteSpace(options.HttpToken))
            options.HttpToken = Environment.GetEnvironmentVariable("VELOXDEV_MCP_TOKEN");

        if (options.Http && string.IsNullOrWhiteSpace(options.HttpToken))
            throw new CliUsageException("--http requires --http-token or VELOXDEV_MCP_TOKEN.");

        return options;
    }

    private static (string Name, string? Value) Split(string raw)
    {
        var index = raw.IndexOf('=');
        return index < 0 ? (raw, null) : (raw[..index], raw[(index + 1)..]);
    }

    private static int ParseInt(string text, string name)
        => int.TryParse(text, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new CliUsageException($"Option '{name}' expects an integer, got '{text}'.");
}

/// <summary>The caller asked for something the command line cannot express.</summary>
internal sealed class CliUsageException(string message) : Exception(message);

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
          veloxdev doctor [--archive <graph.json>] [--manifest <path>] [--assembly <path>] [--json]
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
          --strict-security      Opt-in stricter profile: verify every restored package's signature (with --restore),
                                 refuse --http-token on the command line, and require HTTPS when the HTTP host is
                                 not loopback. Defaults stay unchanged.
          --strict-plugin-versions
                                 Refuse to load a plugin whose VeloxDev.Core / Extensions.Agent / Extensions.Execution reference has a
                                 different major version than the host. Default is to load it and warn.
          --plugin-allowlist <path>
                                 Trust plugin files only when their SHA-256 is in this host-side allowlist. The
                                 archive manifest is never a trust root. One 64-hex hash per line, optionally
                                 followed by a label; '#' comments and blank lines are ignored. Workspace-checked
                                 with --workspace and required to exist. Applies to every plugin assembly and
                                 native library the CLI loads, including transitive dependencies.
          --plugin-signer <thumbprint>
                                 Trust a plugin only when its Authenticode signer certificate matches this
                                 thumbprint. Repeatable; Windows only. With both options set, both checks
                                 must pass. Without either option plugin files are loaded unverified, as before.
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
          --allow-command <name> Allowlist one component command for ExecuteCommandOnNode / ExecuteCommandById.
                                 Repeatable; mcp mode only. The command name may omit the "Command" suffix.
          --deny-tool <name>     Remove a tool from the MCP surface. Repeatable; takes precedence over --allow-tool.
          --allow-tool <name>    Expose only these tools. Repeatable; when present, every other tool is removed.
          --read-only            Expose only read-only tools: mutation, layout, execution, redirect and the archive
                                 write/load/apply tools are removed. GetCapabilities reflects the effective surface.
          --http                 Serve MCP over Streamable HTTP/SSE instead of stdio.
          --http-host <host>     Interface to bind (default 127.0.0.1). Binding a non-loopback address exposes the
                                 unauthenticated /health and /ready endpoints; put TLS and a proxy in front.
          --http-port <n>        HTTP(S) port (default 8787).
          --http-token <token>   Bearer token for HTTP. Lower precedence than --http-token-file and
                                 VELOXDEV_MCP_TOKEN. Passing it on the command line warns on stderr: the value is
                                 visible in the process list.
          --http-token-file <path>
                                 Read the bearer token from the first non-empty line. Precedence:
                                 file > VELOXDEV_MCP_TOKEN > --http-token. Required for --http unless one is set.
          --http-max-body-bytes <n>
                                 Largest request body Kestrel accepts (default 4194304 = 4 MiB).
          --http-rate-limit <n>  Requests per minute per remote IP on the MCP endpoint (default 0 = off).
                                 /health and /ready are exempt.
          --http-cert <pfx>      PKCS#12 certificate; when set the server uses HTTPS instead of HTTP.
          --http-cert-password <pwd>
                                 Password for --http-cert.
          --http-cert-pem <pem>  PEM certificate chain for HTTPS; requires --http-key-pem.
          --http-key-pem <key>   PEM private key that goes with --http-cert-pem.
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
          --log-level <trace|debug|info|warn|error>
                                 Minimum CLI log level on stderr (default warn, which keeps stdio quiet).
          --log-format <text|json>
                                 CLI log format on stderr (default text). JSON lines carry ts, level, event and fields.
          --metrics              Expose GetMetrics over MCP. --http enables metrics automatically.
          --audit-file <path>    Append every tool audit entry as JSONL and flush after each call. GetAuditLog
                                 still reads the in-memory ring.
          --workspace <dir>      Restrict every file path this process reads or writes (archive, manifest,
                                 assemblies, checkpoint, log, SaveArchive) to this existing directory.
          --json                 doctor only: print the report as one JSON object.
          --max-concurrent-runs <n>
                                 How many isolated worker processes may run at once (default 2; 0 = unlimited).
                                 Excess calls wait for a slot.
          --worker-kill-grace-ms <n>
                                 Extra time after a run's timeout before the server kills the worker (default
                                 5000). Tests and tightly controlled hosts can lower it.
          --worker-max-memory-mb <n>
                                 Set DOTNET_GCHeapHardLimit on worker processes (hex bytes). Omit for the runtime default.
          --max-result-chars <n> Truncate any tool result longer than n characters with a clear envelope
                                 (0 = no CLI cap; the library's own native cap still applies).
          --save-lock-timeout-ms <n>
                                 How long SaveArchive waits for <archive>.lock before failing (default 10000).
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

        doctor checks the runtime, archive/manifest parse, assembly files, plugin version drift (assembly metadata
        only, no code is loaded), workspace containment, HTTP token presence and execution mode. It exits 0 when
        there are no errors and 1 otherwise; warnings alone still exit 0.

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

        HTTP endpoints (--http):
          GET /health             200 {"status":"ok"}. Unauthenticated.
          GET /ready              200 while serving, 503 during shutdown. Unauthenticated.
          GET /metrics            Prometheus text. Requires the bearer token.
          other paths             MCP Streamable HTTP. Requires the bearer token.
        """;

    public string Mode { get; private set; } = "mcp";
    public string? Archive { get; private set; }
    public string? Manifest { get; private set; }
    public string? RootType { get; private set; }
    public List<string> Assemblies { get; } = [];
    public List<string> RestoreSources { get; } = [];
    public bool Restore { get; private set; }
    public bool VerifyPackageSignatures { get; private set; }
    public bool StrictSecurity { get; private set; }
    public bool StrictPluginVersions { get; private set; }

    /// <summary>The host-side SHA-256 allowlist for plugin files, or <c>null</c> when none was configured.</summary>
    public string? PluginAllowlist { get; private set; }

    /// <summary>Normalized Authenticode signer thumbprints every plugin must match when the list is non-empty.</summary>
    public List<string> PluginSigners { get; } = [];
    public bool SingleArchive { get; private set; }
    public bool NoAssemblyCopy { get; private set; }
    public bool NoRunCsv { get; private set; }
    public bool AllowExecution { get; private set; }
    public bool ReadOnly { get; private set; }
    public List<string> AllowedTools { get; } = [];
    public List<string> DeniedTools { get; } = [];
    public bool InProcessExecution { get; private set; }
    public bool Http { get; private set; }
    public string HttpHost { get; private set; } = "127.0.0.1";
    public int HttpPort { get; private set; } = 8787;
    public string? HttpToken { get; private set; }
    public string? HttpTokenFile { get; private set; }
    public HttpTokenSource HttpTokenSource { get; private set; } = HttpTokenSource.None;

    /// <summary>Whether <c>--http-token</c> appeared on the command line, even if a file or env var won precedence.</summary>
    public bool HttpTokenArgumentSupplied { get; private set; }
    public int HttpMaxBodyBytes { get; private set; } = 4 * 1024 * 1024;
    public int HttpRateLimit { get; private set; }
    public string? HttpCert { get; private set; }
    public string? HttpCertPassword { get; private set; }
    public string? HttpCertPem { get; private set; }
    public string? HttpKeyPem { get; private set; }
    public bool HttpUsesHttps => HttpCert is not null || HttpCertPem is not null;
    public bool Force { get; private set; }
    public bool NodeResult { get; private set; }
    public string? OutputTree { get; private set; }
    public int? StartNode { get; private set; }
    public string? Seed { get; private set; }
    public int? TimeoutMs { get; private set; }
    public int? RedirectOnError { get; private set; }
    public string? CheckpointFile { get; private set; }
    public string? LogFile { get; private set; }
    public CliLogLevel LogLevel { get; private set; } = CliLogLevel.Warn;
    public bool LogJson { get; private set; }
    public bool Metrics { get; private set; }
    public string? AuditFile { get; private set; }

    /// <summary>Metrics are exposed in HTTP mode without an extra flag; stdio keeps them opt-in.</summary>
    public bool MetricsEnabled => Metrics || Http;
    public string? Workspace { get; private set; }

    /// <summary>Component commands the agent may invoke through the generic command tools.</summary>
    public List<string> AllowedCommands { get; } = [];

    // worker 的 snapshot 写在父进程的临时目录；它是宿主自己的临时文件，不按用户 --workspace 校验。
    internal bool HostTransientArchive { get; private set; }

    public int MaxConcurrentRuns { get; private set; } = 2;
    public int WorkerKillGraceMs { get; private set; } = 5_000;
    public int? WorkerMaxMemoryMb { get; private set; }
    public int MaxResultChars { get; private set; }
    public int SaveLockTimeoutMs { get; private set; } = 10_000;
    public bool ShowHelp { get; private set; }
    public bool ShowVersion { get; private set; }
    public bool Json { get; private set; }

    private CliOptions() { }

    /// <summary>Builds the options a worker process uses to load its snapshot; worker mode is internal.</summary>
    internal static CliOptions CreateWorker(
        string archive,
        IReadOnlyList<string> assemblies,
        string? rootType,
        string? checkpointFile,
        string? logFile,
        string? workspace,
        string? pluginAllowlist = null,
        IReadOnlyList<string>? pluginSigners = null)
    {
        var options = new CliOptions
        {
            Mode = "worker",
            Archive = archive,
            RootType = rootType,
            CheckpointFile = checkpointFile,
            LogFile = logFile,
            Workspace = workspace,
            PluginAllowlist = pluginAllowlist,
            HostTransientArchive = true,
            AllowExecution = true,
            InProcessExecution = true,
        };
        options.Assemblies.AddRange(assemblies);
        if (pluginSigners is not null) options.PluginSigners.AddRange(pluginSigners);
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
        if (mode is not ("mcp" or "run" or "init" or "doctor"))
            throw new CliUsageException($"Unknown command '{mode}'. Expected 'mcp', 'run', 'init' or 'doctor'.");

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
                case "--strict-security":
                    options.StrictSecurity = true;
                    break;
                case "--strict-plugin-versions":
                    options.StrictPluginVersions = true;
                    break;
                case "--plugin-allowlist":
                    var allowlist = Value();
                    if (string.IsNullOrWhiteSpace(allowlist))
                        throw new CliUsageException("--plugin-allowlist requires a path.");
                    options.PluginAllowlist = allowlist;
                    break;
                case "--plugin-signer":
                    AddSigner(options.PluginSigners, Value());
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
                case "--allow-command":
                    AddCommandName(options.AllowedCommands, Value());
                    break;
                case "--read-only":
                    options.ReadOnly = true;
                    break;
                case "--allow-tool":
                    AddToolName(options.AllowedTools, Value(), name);
                    break;
                case "--deny-tool":
                    AddToolName(options.DeniedTools, Value(), name);
                    break;
                case "--http":
                    options.Http = true;
                    break;
                case "--http-host":
                    options.HttpHost = Value();
                    if (string.IsNullOrWhiteSpace(options.HttpHost))
                        throw new CliUsageException("--http-host cannot be empty.");
                    break;
                case "--http-port":
                    options.HttpPort = ParseInt(Value(), name);
                    if (options.HttpPort is < 1 or > 65535)
                        throw new CliUsageException("--http-port must be between 1 and 65535.");
                    break;
                case "--http-max-body-bytes":
                    options.HttpMaxBodyBytes = ParseInt(Value(), name);
                    if (options.HttpMaxBodyBytes < 1)
                        throw new CliUsageException("--http-max-body-bytes must be at least 1.");
                    break;
                case "--http-rate-limit":
                    options.HttpRateLimit = ParseInt(Value(), name);
                    if (options.HttpRateLimit < 0)
                        throw new CliUsageException("--http-rate-limit cannot be negative (0 = off).");
                    break;
                case "--http-token":
                    options.HttpToken = Value();
                    options.HttpTokenArgumentSupplied = true;
                    break;
                case "--http-token-file":
                    options.HttpTokenFile = Value();
                    break;
                case "--http-cert":
                    options.HttpCert = Value();
                    break;
                case "--http-cert-password":
                    options.HttpCertPassword = Value();
                    break;
                case "--http-cert-pem":
                    options.HttpCertPem = Value();
                    break;
                case "--http-key-pem":
                    options.HttpKeyPem = Value();
                    break;
                case "--force":
                    options.Force = true;
                    break;
                case "--json":
                    options.Json = true;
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
                case "--log-level":
                    options.LogLevel = ParseLogLevel(Value());
                    break;
                case "--log-format":
                    options.LogJson = ParseLogFormat(Value());
                    break;
                case "--metrics":
                    options.Metrics = true;
                    break;
                case "--audit-file":
                    options.AuditFile = Value();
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
                case "--worker-max-memory-mb":
                    options.WorkerMaxMemoryMb = ParseInt(Value(), name);
                    if (options.WorkerMaxMemoryMb < 1)
                        throw new CliUsageException("--worker-max-memory-mb must be at least 1.");
                    break;
                case "--max-result-chars":
                    options.MaxResultChars = ParseInt(Value(), name);
                    if (options.MaxResultChars < 0)
                        throw new CliUsageException("--max-result-chars cannot be negative (0 = no cap).");
                    break;
                case "--save-lock-timeout-ms":
                    options.SaveLockTimeoutMs = ParseInt(Value(), name);
                    if (options.SaveLockTimeoutMs < 0)
                        throw new CliUsageException("--save-lock-timeout-ms cannot be negative.");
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

        if (mode != "doctor" && string.IsNullOrWhiteSpace(options.Archive))
            throw new CliUsageException("--archive is required.");

        if (options.Json && mode != "doctor")
            throw new CliUsageException("--json is only valid for 'doctor'.");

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

        if (mode != "mcp" && (options.ReadOnly || options.AllowedTools.Count > 0 || options.DeniedTools.Count > 0))
            throw new CliUsageException("--allow-tool, --deny-tool and --read-only are only valid for 'mcp'.");

        if (mode != "mcp" && options.AllowedCommands.Count > 0)
            throw new CliUsageException("--allow-command is only valid for 'mcp'.");

        if (mode != "mcp" && (options.Metrics || options.AuditFile is not null))
            throw new CliUsageException("--metrics and --audit-file are only valid for 'mcp'.");

        ValidateHttpOptions(options);

        if (!string.IsNullOrWhiteSpace(options.HttpTokenFile))
        {
            var full = Path.GetFullPath(options.HttpTokenFile);
            if (!File.Exists(full))
                throw new CliUsageException($"--http-token-file was not found: {full}");
            options.HttpToken = FirstNonEmptyLine(full)
                ?? throw new CliUsageException($"--http-token-file contains no non-empty line: {full}");
            options.HttpTokenSource = HttpTokenSource.File;
        }
        else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VELOXDEV_MCP_TOKEN")))
        {
            options.HttpToken = Environment.GetEnvironmentVariable("VELOXDEV_MCP_TOKEN");
            options.HttpTokenSource = HttpTokenSource.Environment;
        }
        else if (!string.IsNullOrWhiteSpace(options.HttpToken))
        {
            options.HttpTokenSource = HttpTokenSource.Argument;
        }

        if (options.Http && string.IsNullOrWhiteSpace(options.HttpToken) && options.Mode != "doctor")
            throw new CliUsageException(
                "--http requires a bearer token: pass --http-token-file or --http-token, or set VELOXDEV_MCP_TOKEN.");

        // Only an explicit --restore has anything to verify, so the implied flag cannot trip the
        // "--verify-package-signatures requires --restore" rule above.
        if (options.StrictSecurity && options.Restore)
            options.VerifyPackageSignatures = true;

        if (options.StrictSecurity)
        {
            if (options.Http && options.HttpTokenArgumentSupplied)
                throw new CliUsageException(
                    "--strict-security refuses --http-token on the command line; use --http-token-file or VELOXDEV_MCP_TOKEN.");

            if (options.Http && !options.HttpUsesHttps && !IsLoopbackHost(options.HttpHost))
                throw new CliUsageException(
                    "--strict-security requires HTTPS (--http-cert or --http-cert-pem/--http-key-pem) when binding a non-loopback host.");
        }

        return options;
    }

    private static bool IsLoopbackHost(string host)
        => host is "127.0.0.1" or "::1" or "[::1]"
           || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);

    private static void ValidateHttpOptions(CliOptions options)
    {
        var hasHttpOptions = options.HttpCert is not null || options.HttpCertPem is not null
            || options.HttpKeyPem is not null || options.HttpCertPassword is not null
            || options.HttpTokenFile is not null;
        if (!options.Http && hasHttpOptions)
            throw new CliUsageException(
                "--http-cert, --http-cert-pem, --http-key-pem, --http-cert-password and --http-token-file require --http.");

        if (options.HttpCert is not null && options.HttpCertPem is not null)
            throw new CliUsageException("Pass either --http-cert (PKCS#12) or --http-cert-pem/--http-key-pem, not both.");

        if (options.HttpCertPem is not null && options.HttpKeyPem is null)
            throw new CliUsageException("--http-cert-pem requires --http-key-pem.");

        if (options.HttpKeyPem is not null && options.HttpCertPem is null)
            throw new CliUsageException("--http-key-pem requires --http-cert-pem.");

        if (options.HttpCertPassword is not null && options.HttpCert is null)
            throw new CliUsageException("--http-cert-password requires --http-cert.");
    }

    private static void AddToolName(List<string> target, string value, string option)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new CliUsageException($"Option '{option}' requires a non-empty tool name.");
        target.Add(value.Trim());
    }

    private static void AddSigner(List<string> target, string value)
    {
        var normalized = PluginTrustPolicy.NormalizeThumbprint(value);
        if (!target.Contains(normalized, StringComparer.OrdinalIgnoreCase)) target.Add(normalized);
    }

    private static void AddCommandName(List<string> target, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new CliUsageException("Option '--allow-command' requires a non-empty command name.");
        var name = value.Trim();
        if (!name.EndsWith("Command", StringComparison.OrdinalIgnoreCase)) name += "Command";
        if (!target.Contains(name, StringComparer.OrdinalIgnoreCase)) target.Add(name);
    }

    private static string? FirstNonEmptyLine(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }

        return null;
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

    private static CliLogLevel ParseLogLevel(string text) => text.ToLowerInvariant() switch
    {
        "trace" => CliLogLevel.Trace,
        "debug" => CliLogLevel.Debug,
        "info" => CliLogLevel.Info,
        "warn" or "warning" => CliLogLevel.Warn,
        "error" => CliLogLevel.Error,
        _ => throw new CliUsageException(
            $"--log-level expects trace, debug, info, warn or error, got '{text}'."),
    };

    private static bool ParseLogFormat(string text) => text.ToLowerInvariant() switch
    {
        "text" => false,
        "json" => true,
        _ => throw new CliUsageException($"--log-format expects text or json, got '{text}'."),
    };
}

/// <summary>The caller asked for something the command line cannot express.</summary>
internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>Where the effective HTTP bearer token came from, for reporting without printing the value.</summary>
internal enum HttpTokenSource
{
    None,
    File,
    Environment,
    Argument,
}

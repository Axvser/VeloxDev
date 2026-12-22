namespace VeloxDev.Cli;

/// <summary>What the process was asked to do, and with which archive.</summary>
internal sealed class CliOptions
{
    public const string Usage = """
        VeloxDev.Cli — one MCP server over a workspace of isolated task workers.

        Usage:
          veloxdev mcp --workspace <dir> [options]
          veloxdev task <list|create|show|import|delete> --workspace <dir> [options]
          veloxdev run --workspace <dir> --task <id> --start <n> [--node-result]
          veloxdev doctor --workspace <dir> [--json]
          veloxdev update [--check | --list] [--json] [--prerelease]
          veloxdev skills <install|update|check> --dest <dir> [options]
          veloxdev templates [list|check|install|update|uninstall] [options]
          veloxdev --version

        The MCP surface is static: every task-scoped tool requires a taskId returned by
        ListTasks or CreateTask. Tasks live under <workspace>/tasks/<uuid>/; each one owns
        a .task.json, a source/ directory and a disposable runtime/ snapshot.

        MCP options:
          --config <path>                Optional host config JSON. Command-line options win; paths inside
                                         the file resolve relative to the file's directory.
          --workspace <dir>              Required. The only path root for the host.
          --sandbox <mode>               auto | native | windows | docker | best-effort.
          --docker-image <image>         Image for --sandbox docker (default veloxdev-taskworker:local).
          --task-memory-mb <n>           Worker memory limit (default 1024).
          --task-cpu-percent <n>         Worker CPU limit (default 100).
          --task-max-processes <n>       Worker process-tree limit (default 64).
          --task-max-open-files <n>      Worker file-handle limit (default 4096).
          --max-task-workers <n>         Concurrent workers (default 4).
          --task-idle-minutes <n>        Idle eviction threshold (default 15).
          --task-start-timeout-ms <n>    Worker startup timeout (default 60000).
          --task-call-timeout-ms <n>     Per-call timeout (default 300000).
          --task-max-failures <n>        Failures before a task is faulted (default 3).
          --max-tasks <n>                Workspace task limit (default 10000).
          --import-root <dir>            Repeatable; task creation may copy sources from here.

          --allow-execution              Expose the tools that run node business code.
          --allow-command <name>         Repeatable; expose the generic component-command tools.
          --read-only                    Remove mutation, layout, execution and archive-write tools.
          --allow-tool <name>            Repeatable; expose only these tools.
          --deny-tool <name>             Repeatable; wins over --allow-tool.
          --metrics                      Expose GetMetrics in stdio mode (HTTP enables it).
          --max-result-chars <n>         Truncate tool results above n characters (0 = no CLI cap).
          --plugin-allowlist <path>      Host-side SHA-256 allowlist; verified before a task import.
          --plugin-signer <thumbprint>   Host-side Authenticode signer; verified before a task import.

          --http                         Serve Streamable HTTP instead of stdio.
          --http-host <host>             Default 127.0.0.1.
          --http-port <n>                Default 8787.
          --http-token <token>           Bearer token; prefer --http-token-file.
          --http-token-file <path>       First non-empty line is the token (reloaded when it changes).
          --http-token-subject <name>    Subject recorded for the legacy single token (default "default").
          --http-credentials-file <path> JSON with scoped tokens and/or client-certificate identities.
          --http-max-body-bytes <n>      Default 4194304.
          --http-rate-limit <n>          Requests per minute per principal/IP (default 600; 0 = off).
          --http-auth-max-failures <n>   Failed logins per IP before temporary refusal (default 10).
          --http-auth-failure-window-seconds <n>  Failure window (default 60).
          --http-trusted-proxy <ip|cidr> Repeatable; peer trusted for X-Forwarded-For/Proto.
          --http-cert <pfx>              PKCS#12 certificate; enables HTTPS (reloaded on change).
          --http-cert-password <pwd>     Prefer --http-cert-password-file or VELOXDEV_HTTP_CERT_PASSWORD.
          --http-cert-password-file <path> First non-empty line is the PFX password.
          --http-cert-pem <pem>          PEM chain; requires --http-key-pem.
          --http-key-pem <key>
          --http-tls-min-version <1.2|1.3>  Minimum TLS version (default 1.2).
          --http-client-ca <pem>         Require client certificates chained to this CA (mTLS).
          --http-client-cert <sha256>    Repeatable; allowed client certificate SHA-256 thumbprint.
          --http-client-scopes <list>    Scopes granted to CA-only client certificates.
          --oidc-issuer <url>            OIDC issuer for JWT bearer authentication.
          --oidc-audience <aud>          Required JWT audience.
          --oidc-jwks <url>              Optional explicit JWKS URL (else discovery).
          --oidc-scope-prefix <prefix>   Scope claim prefix (default "veloxdev:").
          --audit-file <path>            Append-only JSON Lines audit log (HTTP default <workspace>/audit/audit.jsonl).
          --audit-otlp-endpoint <url>    Optional OTLP/HTTP JSON logs endpoint (for example .../v1/logs).
          --log-level <level>            trace | debug | info | warn | error (default warn).
          --log-format <format>          text | json (default text).

        Task commands:
          veloxdev task list   --workspace <dir> [--query text] [--limit n] [--json]
          veloxdev task create --workspace <dir> --description text
                               [--source-archive path] [--manifest path]
                               [--assembly path]... [--root-type name]
                               [--import-root dir]... [--request-id id]
          veloxdev task show   --workspace <dir> --id <task-id>
          veloxdev task import --workspace <dir> --id <task-id> --source-archive path
                               [--manifest path] [--assembly path]... [--root-type name]
          veloxdev task delete --workspace <dir> --id <task-id> [--permanent]

        Version and skills:
          veloxdev update --list   [--json] [--prerelease] [--source <url>]
          veloxdev update --check  [--json] [--prerelease]
          veloxdev skills install|update|check --dest <dir>
                           [--repo <owner/name>] [--ref <ref>] [--subdir <name>]
                           [--dry-run] [--json] [--no-clean] [--timeout <seconds>]

          update reads the NuGet V3 service index; --list prints every published
          version with its publish date and listed/installed state. skills fetches
          the skills tree from GitHub directly; .veloxdev-skills.json drives stale
          file cleanup. templates manages the seven VeloxDev item-template packs
          through `dotnet new`; a local folder mount is removed before the NuGet
          install. None of these commands runs inside the MCP server.

        The host config accepts only host-level keys (workspace, sandbox, worker limits, HTTP/TLS,
        policy, logging). It has no archive, manifest or assembly keys and no inline bearer token;
        use httpTokenFile for the token. Unknown keys are refused by name.

        The task manifest carries assemblies, packages, rootType and allowedCommands, but it never
        grants execution or changes the tool surface. --allow-execution and --allow-command are
        host-level decisions. Loading an assembly runs its code; imports are verified first and
        loaded only from the disposable runtime snapshot.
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
    public int HttpRateLimit { get; private set; } = 600;
    public string? HttpCert { get; private set; }
    public string? HttpCertPassword { get; private set; }
    public string? HttpCertPasswordFile { get; private set; }
    public bool HttpCertPasswordArgumentSupplied { get; private set; }
    public string? HttpCertPem { get; private set; }
    public string? HttpKeyPem { get; private set; }
    public string HttpTlsMinVersion { get; private set; } = "1.2";
    public bool HttpUsesHttps => HttpCert is not null || HttpCertPem is not null;
    public string? HttpCredentialsFile { get; private set; }
    public string HttpTokenSubject { get; private set; } = "default";
    public string? HttpClientCa { get; private set; }
    public List<string> HttpClientCertThumbprints { get; } = [];
    public string HttpClientScopes { get; private set; } = "read,write,execute,admin";
    public List<string> HttpTrustedProxies { get; } = [];
    public int HttpAuthMaxFailures { get; private set; } = 10;
    public int HttpAuthFailureWindowSeconds { get; private set; } = 60;
    public string? OidcIssuer { get; private set; }
    public string? OidcAudience { get; private set; }
    public string? OidcJwks { get; private set; }
    public string? OidcScopePrefix { get; private set; } = "veloxdev:";
    public string? AuditOtlpEndpoint { get; private set; }

    public bool HasHttpAuthentication =>
        !string.IsNullOrWhiteSpace(HttpToken)
        || !string.IsNullOrWhiteSpace(HttpCredentialsFile)
        || !string.IsNullOrWhiteSpace(OidcIssuer)
        || !string.IsNullOrWhiteSpace(HttpClientCa)
        || HttpClientCertThumbprints.Count > 0;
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

    public int MaxResultChars { get; private set; }
    public int SaveLockTimeoutMs { get; private set; } = 10_000;
    public bool ShowHelp { get; private set; }
    public bool ShowVersion { get; private set; }
    public bool Json { get; private set; }

    // 区分配置文件里的 token 与命令行的 --http-token，用于来源诊断和 strict-security。
    internal bool HttpTokenFromConfig { get; private set; }

    private CliOptions() { }

    public static CliOptions Parse(string[] args)
    {
        if (args.Length == 0) return new CliOptions { ShowHelp = true };

        if (args[0] is "--help" or "-h" or "help")
            return new CliOptions { ShowHelp = true };

        if (args[0] is "--version" or "-v" or "version")
            return new CliOptions { ShowVersion = true };

        var mode = args[0];
        if (mode is not ("mcp" or "run" or "doctor"))
            throw new CliUsageException($"Unknown command '{mode}'. Expected 'mcp', 'run' or 'doctor'.");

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
                    options.HttpCertPasswordArgumentSupplied = true;
                    break;
                case "--http-cert-password-file":
                    options.HttpCertPasswordFile = Value();
                    break;
                case "--http-cert-pem":
                    options.HttpCertPem = Value();
                    break;
                case "--http-key-pem":
                    options.HttpKeyPem = Value();
                    break;
                case "--http-tls-min-version":
                    var tlsMin = Value();
                    if (tlsMin is not ("1.2" or "1.3"))
                        throw new CliUsageException("--http-tls-min-version expects 1.2 or 1.3.");
                    options.HttpTlsMinVersion = tlsMin;
                    break;
                case "--http-credentials-file":
                    options.HttpCredentialsFile = Value();
                    break;
                case "--http-token-subject":
                    var tokenSubject = Value();
                    if (string.IsNullOrWhiteSpace(tokenSubject))
                        throw new CliUsageException("--http-token-subject cannot be empty.");
                    options.HttpTokenSubject = tokenSubject.Trim();
                    break;
                case "--http-client-ca":
                    options.HttpClientCa = Value();
                    break;
                case "--http-client-cert":
                    options.HttpClientCertThumbprints.Add(CredentialFile.NormalizeThumbprint(Value()));
                    break;
                case "--http-client-scopes":
                    var clientScopes = Value();
                    ToolScopes.ParseList(clientScopes, emptyMeansAll: true); // 提前校验名称。
                    options.HttpClientScopes = clientScopes;
                    break;
                case "--http-trusted-proxy":
                    options.HttpTrustedProxies.Add(Value());
                    break;
                case "--http-auth-max-failures":
                    options.HttpAuthMaxFailures = ParseInt(Value(), name);
                    if (options.HttpAuthMaxFailures < 1)
                        throw new CliUsageException("--http-auth-max-failures must be at least 1.");
                    break;
                case "--http-auth-failure-window-seconds":
                    options.HttpAuthFailureWindowSeconds = ParseInt(Value(), name);
                    if (options.HttpAuthFailureWindowSeconds < 1)
                        throw new CliUsageException("--http-auth-failure-window-seconds must be at least 1.");
                    break;
                case "--oidc-issuer":
                    options.OidcIssuer = Value();
                    break;
                case "--oidc-audience":
                    options.OidcAudience = Value();
                    break;
                case "--oidc-jwks":
                    options.OidcJwks = Value();
                    break;
                case "--oidc-scope-prefix":
                    options.OidcScopePrefix = Value();
                    break;
                case "--audit-otlp-endpoint":
                    options.AuditOtlpEndpoint = Value();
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
            options.HttpTokenSource = options.HttpTokenFromConfig ? HttpTokenSource.Config : HttpTokenSource.Argument;
        }

        if (!string.IsNullOrWhiteSpace(options.HttpCertPasswordFile))
        {
            var passwordFile = Path.GetFullPath(options.HttpCertPasswordFile);
            if (!File.Exists(passwordFile))
                throw new CliUsageException($"--http-cert-password-file was not found: {passwordFile}");
            options.HttpCertPassword = SecretFiles.ReadFirstNonEmptyLine(passwordFile)
                ?? throw new CliUsageException($"--http-cert-password-file contains no non-empty line: {passwordFile}");
        }
        else if (string.IsNullOrWhiteSpace(options.HttpCertPassword)
                 && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VELOXDEV_HTTP_CERT_PASSWORD")))
        {
            options.HttpCertPassword = Environment.GetEnvironmentVariable("VELOXDEV_HTTP_CERT_PASSWORD");
        }

        if (options.Http && !options.HasHttpAuthentication && options.Mode != "doctor")
            throw new CliUsageException(
                "--http requires an authentication mechanism: --http-token-file, --http-token, VELOXDEV_MCP_TOKEN, --http-credentials-file, OIDC (--oidc-issuer/--oidc-audience) or a client certificate.");

        // Only an explicit --restore has anything to verify, so the implied flag cannot trip the
        // "--verify-package-signatures requires --restore" rule above.
        if (options.StrictSecurity && options.Restore)
            options.VerifyPackageSignatures = true;

        // 非 loopback 明文 HTTP 一律拒绝；TLS 终止由受信任代理承担时必须显式声明代理地址。
        if (options.Http && !options.HttpUsesHttps && !IsLoopbackHost(options.HttpHost) && options.HttpTrustedProxies.Count == 0)
            throw new CliUsageException(
                "Binding a non-loopback address over plain HTTP requires HTTPS (--http-cert/--http-cert-pem) or --http-trusted-proxy for a TLS-terminating proxy.");

        if (options.StrictSecurity)
        {
            if (options.Http && options.HttpTokenArgumentSupplied)
                throw new CliUsageException(
                    "--strict-security refuses --http-token on the command line; use --http-token-file or VELOXDEV_MCP_TOKEN.");

            if (options.Http && options.HttpCertPasswordArgumentSupplied)
                throw new CliUsageException(
                    "--strict-security refuses --http-cert-password on the command line; use --http-cert-password-file or VELOXDEV_HTTP_CERT_PASSWORD.");

            if (options.Http && !options.HttpUsesHttps && !IsLoopbackHost(options.HttpHost) && options.HttpTrustedProxies.Count == 0)
                throw new CliUsageException(
                    "--strict-security requires HTTPS (--http-cert or --http-cert-pem/--http-key-pem) when binding a non-loopback host.");
        }

        return options;
    }

    private static string NormalizeCommandName(string value)
    {
        var name = value.Trim();
        return name.EndsWith("Command", StringComparison.OrdinalIgnoreCase) ? name : name + "Command";
    }

    private static bool IsLoopbackHost(string host)
        => host is "127.0.0.1" or "::1" or "[::1]"
           || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);

    private static void ValidateHttpOptions(CliOptions options)
    {
        var hasHttpOptions = options.HttpCert is not null || options.HttpCertPem is not null
            || options.HttpKeyPem is not null || options.HttpCertPassword is not null
            || options.HttpCertPasswordFile is not null
            || options.HttpTokenFile is not null || options.HttpCredentialsFile is not null
            || options.HttpClientCa is not null || options.HttpClientCertThumbprints.Count > 0
            || options.HttpTrustedProxies.Count > 0;
        if (!options.Http && hasHttpOptions)
            throw new CliUsageException(
                "--http-cert, --http-cert-pem, --http-key-pem, --http-cert-password, --http-cert-password-file, --http-credentials-file, --http-client-ca, --http-client-cert, --http-trusted-proxy and --http-token-file require --http.");

        if (options.HttpCert is not null && options.HttpCertPem is not null)
            throw new CliUsageException("Pass either --http-cert (PKCS#12) or --http-cert-pem/--http-key-pem, not both.");

        if (options.HttpCertPem is not null && options.HttpKeyPem is null)
            throw new CliUsageException("--http-cert-pem requires --http-key-pem.");

        if (options.HttpKeyPem is not null && options.HttpCertPem is null)
            throw new CliUsageException("--http-key-pem requires --http-cert-pem.");

        if ((options.HttpCertPassword is not null || options.HttpCertPasswordFile is not null) && options.HttpCert is null)
            throw new CliUsageException("--http-cert-password and --http-cert-password-file require --http-cert.");

        if (options.HttpTrustedProxies.Count > 0)
            TrustedProxySet.Parse(options.HttpTrustedProxies);

        var hasOidc = options.OidcIssuer is not null || options.OidcAudience is not null || options.OidcJwks is not null;
        if (hasOidc)
        {
            if (!options.Http)
                throw new CliUsageException("OIDC options require --http.");
            if (string.IsNullOrWhiteSpace(options.OidcIssuer) || string.IsNullOrWhiteSpace(options.OidcAudience))
                throw new CliUsageException("OIDC authentication requires both --oidc-issuer and --oidc-audience.");
            JwtAuthenticator.ValidateSecureUri(options.OidcIssuer, "OIDC issuer");
            if (!string.IsNullOrWhiteSpace(options.OidcJwks))
                JwtAuthenticator.ValidateSecureUri(options.OidcJwks, "OIDC JWKS");
        }

        if (options.HttpCredentialsFile is not null)
        {
            var credentialPath = Path.GetFullPath(options.HttpCredentialsFile);
            if (!File.Exists(credentialPath))
                throw new CliUsageException($"--http-credentials-file was not found: {credentialPath}");
        }

        if (options.HttpClientCa is not null)
        {
            var caPath = Path.GetFullPath(options.HttpClientCa);
            if (!File.Exists(caPath))
                throw new CliUsageException($"--http-client-ca was not found: {caPath}");
        }

        if (options.AuditOtlpEndpoint is not null
            && (!Uri.TryCreate(options.AuditOtlpEndpoint, UriKind.Absolute, out var otlp)
                || (otlp.Scheme != Uri.UriSchemeHttp && otlp.Scheme != Uri.UriSchemeHttps)))
            throw new CliUsageException("--audit-otlp-endpoint must be an absolute http(s) URL.");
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
        var name = NormalizeCommandName(value);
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
    Config,
}

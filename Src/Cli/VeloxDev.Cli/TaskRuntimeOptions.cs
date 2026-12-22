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

    /// <summary>Parses <c>mcp</c> options, applying an optional host config first.</summary>
    public static TaskRuntimeOptions Parse(string[] args)
    {
        var configPath = FindConfig(args);
        var config = configPath is null ? null : HostConfig.Load(configPath);

        string? workspace = config?.Workspace;
        var sandbox = config?.Sandbox is { } configuredSandbox
            ? ParseSandbox(configuredSandbox)
            : SandboxKind.Auto;
        string? dockerImage = config?.DockerImage;
        var memoryMb = config?.TaskMemoryMb ?? 1024;
        var cpuPercent = config?.TaskCpuPercent ?? 100;
        var maxProcesses = config?.TaskMaxProcesses ?? 64;
        var maxOpenFiles = config?.TaskMaxOpenFiles ?? 4096;
        var maxWorkers = config?.MaxTaskWorkers ?? 4;
        var idleMinutes = config?.TaskIdleMinutes ?? 15;
        var startTimeoutMs = config?.TaskStartTimeoutMs ?? 60_000;
        var callTimeoutMs = config?.TaskCallTimeoutMs ?? 300_000;
        var maxFailures = config?.TaskMaxFailures ?? 3;
        var maxTasks = config?.MaxTasks ?? 10_000;
        var importRoots = new List<string>(config?.ImportRoots ?? []);
        var hostArguments = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--config=", StringComparison.Ordinal))
                continue;
            if (args[i] == "--config")
            {
                _ = Next(args, ref i);
                continue;
            }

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

        var configHostArguments = ConfigHostArguments(config);
        var hostOptions = CliOptions.Parse(
            [
                "mcp",
                "--archive", SyntheticArchive,
                "--in-process-execution",
                .. configHostArguments,
                .. hostArguments,
            ]);

        var workerHostArguments = WorkerHostArguments(hostOptions);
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

    private static string? FindConfig(string[] args)
    {
        string? path = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--config=", StringComparison.Ordinal))
            {
                path = args[i]["--config=".Length..];
                continue;
            }

            if (args[i] != "--config") continue;
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                throw new CliUsageException("--config requires a path.");
            path = args[++i];
        }

        if (path is not null && string.IsNullOrWhiteSpace(path))
            throw new CliUsageException("--config requires a path.");
        return path;
    }

    // 配置文件只补充命令行没给的值；列表类选项由 CliOptions 合并，配置在前、命令行在后。
    private static List<string> ConfigHostArguments(HostConfig? config)
    {
        var arguments = new List<string>();
        if (config is null) return arguments;

        if (config.AllowExecution == true) arguments.Add("--allow-execution");
        foreach (var command in config.AllowedCommands)
        {
            arguments.Add("--allow-command");
            arguments.Add(command);
        }

        if (config.ReadOnly == true) arguments.Add("--read-only");
        foreach (var tool in config.AllowedTools)
        {
            arguments.Add("--allow-tool");
            arguments.Add(tool);
        }

        foreach (var tool in config.DeniedTools)
        {
            arguments.Add("--deny-tool");
            arguments.Add(tool);
        }

        if (config.Metrics == true) arguments.Add("--metrics");
        if (config.MaxResultChars is { } maxResultChars)
        {
            arguments.Add("--max-result-chars");
            arguments.Add(maxResultChars.ToString(CultureInfo.InvariantCulture));
        }

        if (config.StrictSecurity == true) arguments.Add("--strict-security");
        if (config.StrictPluginVersions == true) arguments.Add("--strict-plugin-versions");
        if (config.PluginAllowlist is { } allowlist)
        {
            arguments.Add("--plugin-allowlist");
            arguments.Add(allowlist);
        }

        foreach (var signer in config.PluginSigners)
        {
            arguments.Add("--plugin-signer");
            arguments.Add(signer);
        }

        if (config.Http == true) arguments.Add("--http");
        if (config.HttpHost is { } host)
        {
            arguments.Add("--http-host");
            arguments.Add(host);
        }

        if (config.HttpPort is { } port)
        {
            arguments.Add("--http-port");
            arguments.Add(port.ToString(CultureInfo.InvariantCulture));
        }

        if (config.HttpTokenFile is { } tokenFile)
        {
            arguments.Add("--http-token-file");
            arguments.Add(tokenFile);
        }

        if (config.HttpTokenSubject is { } tokenSubject)
        {
            arguments.Add("--http-token-subject");
            arguments.Add(tokenSubject);
        }

        if (config.HttpCredentialsFile is { } credentialsFile)
        {
            arguments.Add("--http-credentials-file");
            arguments.Add(credentialsFile);
        }

        if (config.HttpAuthMaxFailures is { } maxFailures)
        {
            arguments.Add("--http-auth-max-failures");
            arguments.Add(maxFailures.ToString(CultureInfo.InvariantCulture));
        }

        if (config.HttpAuthFailureWindowSeconds is { } failureWindow)
        {
            arguments.Add("--http-auth-failure-window-seconds");
            arguments.Add(failureWindow.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var proxy in config.HttpTrustedProxies)
        {
            arguments.Add("--http-trusted-proxy");
            arguments.Add(proxy);
        }

        if (config.HttpMaxBodyBytes is { } maxBody)
        {
            arguments.Add("--http-max-body-bytes");
            arguments.Add(maxBody.ToString(CultureInfo.InvariantCulture));
        }

        if (config.HttpRateLimit is { } rateLimit)
        {
            arguments.Add("--http-rate-limit");
            arguments.Add(rateLimit.ToString(CultureInfo.InvariantCulture));
        }

        if (config.HttpCert is { } cert)
        {
            arguments.Add("--http-cert");
            arguments.Add(cert);
        }

        if (config.HttpCertPassword is { } certPassword)
        {
            arguments.Add("--http-cert-password");
            arguments.Add(certPassword);
        }

        if (config.HttpCertPasswordFile is { } certPasswordFile)
        {
            arguments.Add("--http-cert-password-file");
            arguments.Add(certPasswordFile);
        }

        if (config.HttpCertPem is { } certPem)
        {
            arguments.Add("--http-cert-pem");
            arguments.Add(certPem);
        }

        if (config.HttpKeyPem is { } keyPem)
        {
            arguments.Add("--http-key-pem");
            arguments.Add(keyPem);
        }

        if (config.HttpTlsMinVersion is { } tlsMin)
        {
            arguments.Add("--http-tls-min-version");
            arguments.Add(tlsMin);
        }

        if (config.HttpClientCa is { } clientCa)
        {
            arguments.Add("--http-client-ca");
            arguments.Add(clientCa);
        }

        foreach (var thumbprint in config.HttpClientCertThumbprints)
        {
            arguments.Add("--http-client-cert");
            arguments.Add(thumbprint);
        }

        if (config.HttpClientScopes is { } clientScopes)
        {
            arguments.Add("--http-client-scopes");
            arguments.Add(clientScopes);
        }

        if (config.OidcIssuer is { } oidcIssuer)
        {
            arguments.Add("--oidc-issuer");
            arguments.Add(oidcIssuer);
        }

        if (config.OidcAudience is { } oidcAudience)
        {
            arguments.Add("--oidc-audience");
            arguments.Add(oidcAudience);
        }

        if (config.OidcJwks is { } oidcJwks)
        {
            arguments.Add("--oidc-jwks");
            arguments.Add(oidcJwks);
        }

        if (config.OidcScopePrefix is { } oidcScopePrefix)
        {
            arguments.Add("--oidc-scope-prefix");
            arguments.Add(oidcScopePrefix);
        }

        if (config.AuditFile is { } auditFile)
        {
            arguments.Add("--audit-file");
            arguments.Add(auditFile);
        }

        if (config.AuditOtlpEndpoint is { } auditOtlp)
        {
            arguments.Add("--audit-otlp-endpoint");
            arguments.Add(auditOtlp);
        }

        if (config.LogLevel is { } logLevel)
        {
            arguments.Add("--log-level");
            arguments.Add(logLevel);
        }

        if (config.LogFormat is { } logFormat)
        {
            arguments.Add("--log-format");
            arguments.Add(logFormat);
        }

        return arguments;
    }

    // Worker only receives surface-affecting policy plus logging/result limits; plugin trust stays in the router.
    private static List<string> WorkerHostArguments(CliOptions options)
    {
        var arguments = new List<string>();
        if (options.AllowExecution) arguments.Add("--allow-execution");
        foreach (var command in options.AllowedCommands)
        {
            arguments.Add("--allow-command");
            arguments.Add(command);
        }

        if (options.ReadOnly) arguments.Add("--read-only");
        foreach (var tool in options.AllowedTools)
        {
            arguments.Add("--allow-tool");
            arguments.Add(tool);
        }

        foreach (var tool in options.DeniedTools)
        {
            arguments.Add("--deny-tool");
            arguments.Add(tool);
        }

        if (options.Metrics) arguments.Add("--metrics");
        if (options.MaxResultChars > 0)
        {
            arguments.Add("--max-result-chars");
            arguments.Add(options.MaxResultChars.ToString(CultureInfo.InvariantCulture));
        }

        if (options.StrictPluginVersions) arguments.Add("--strict-plugin-versions");
        arguments.Add("--log-level");
        arguments.Add(options.LogLevel.ToString().ToLowerInvariant());
        arguments.Add("--log-format");
        arguments.Add(options.LogJson ? "json" : "text");
        return arguments;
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

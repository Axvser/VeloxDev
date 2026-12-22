using System.Globalization;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

/// <summary>The one MCP server an agent loads: a static task surface over a workspace of isolated task workers.</summary>
internal static class TaskMcpHost
{
    internal const string Instructions = """
        VeloxDev task workspace.

        1. Call WorkspaceInfo or ListTasks to see the workspace and its tasks.
        2. Call CreateTask when a new isolated task is needed; it returns the task id.
        3. Every task-scoped tool requires taskId. Never invent one: take it from ListTasks or CreateTask.
        4. Editing tools change the worker's in-memory graph. Call SaveArchive(taskId) to persist it, then CloseTask(taskId, save).
        5. A faulted task can be recovered with ResetTask(taskId); the on-disk source is unchanged.
        """;

    public static async Task RunAsync(TaskRuntimeOptions options, CancellationToken cancellationToken = default)
    {
        CliLog.Configure(options.HostOptions.LogLevel, options.HostOptions.LogJson);
        var store = new TaskStore(options.Workspace);
        CleanupWorkspace(store);
        var surface = await BuildSurfaceAsync(options).ConfigureAwait(false);
        await using var registry = new TaskRegistry(store, surface, options.Settings);
        var policy = ToolPolicy.FromOptions(options.HostOptions);
        var metrics = new CliMetrics();
        var trust = PluginTrustPolicy.Create(
            options.HostOptions.PluginAllowlist, options.HostOptions.PluginSigners, options.Workspace);
        var admin = new TaskAdminTools(store, registry, options.Settings, trust);
        using var audit = CreateAudit(options);

        var management = CreateAdminTools(admin, policy, store, metrics, audit);
        var taskTools = CreateTaskTools(
                surface, registry, policy, options.HostOptions.MaxResultChars, metrics, audit)
            .ToArray();

        if (options.HostOptions.Http)
        {
            await RunHttpAsync(options, management, taskTools, metrics, store, registry, audit, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(ToMicrosoftLevel(options.HostOptions.LogLevel));
        builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

        var version = typeof(TaskMcpHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var mcp = builder.Services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation { Name = "VeloxDev.Cli", Version = version };
                server.ServerInstructions = Instructions;
            })
            .WithStdioServerTransport();

        mcp.WithTools(management).WithTools(taskTools)
            .WithResources(new TaskResources(store, registry))
            .WithPrompts(new TaskPrompts());
        await builder.Build().RunAsync(cancellationToken).ConfigureAwait(false);
    }

    private static CliAudit? CreateAudit(TaskRuntimeOptions options)
    {
        var path = options.HostOptions.AuditFile;
        if (string.IsNullOrWhiteSpace(path) && options.HostOptions.Http)
            path = System.IO.Path.Combine(options.Workspace, "audit", "audit.jsonl");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var full = System.IO.Path.GetFullPath(path);
        return new CliAudit(full, options.HostOptions.AuditOtlpEndpoint);
    }

    // 启动时只清理能拿到锁的任务：另一个 router 正打开的任务不能被删快照。
    private static void CleanupWorkspace(TaskStore store)
    {
        var surface = Path.Combine(store.TasksRoot, ".surface");
        if (Directory.Exists(surface))
        {
            foreach (var file in Directory.EnumerateFiles(surface, "*.json"))
            {
                try { File.Delete(file); } catch { /* another startup owns it */ }
            }
        }

        foreach (var task in store.List().Tasks)
        {
            try
            {
                using var taskLock = store.Acquire(task.Id, TimeSpan.Zero);
                TaskImporter.CleanupRuntime(store, task.Id);
            }
            catch (TaskBusyException)
            {
                // A live worker owns it; its snapshot must stay.
            }
            catch (TaskStoreException)
            {
                // A damaged task is reported by the scan; not a startup failure.
            }
        }
    }

    private static IReadOnlyList<McpServerTool> CreateAdminTools(
        TaskAdminTools admin,
        ToolPolicy policy,
        TaskStore store,
        CliMetrics metrics,
        CliAudit? audit)
    {
        var tools = new List<McpServerTool>();
        foreach (var method in typeof(TaskAdminTools).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
            if (attribute?.Name is not { Length: > 0 } name) continue;
            if (!policy.IsAllowed(name, attribute.ReadOnly)) continue;
            var function = AIFunctionFactory.Create(method, admin, name);
            var wrapped = new AuthorizedAIFunction(
                function, name, AdminRequiredScope(name, attribute.ReadOnly), store, metrics, audit);
            tools.Add(McpServerTool.Create(wrapped, new McpServerToolCreateOptions
            {
                ReadOnly = attribute.ReadOnly,
                Destructive = attribute.Destructive,
                OpenWorld = attribute.OpenWorld,
                Idempotent = attribute.Idempotent,
            }));
        }

        return tools;
    }

    private static string AdminRequiredScope(string name, bool readOnly)
    {
        if (readOnly) return ToolScopes.Read;
        return name switch
        {
            "CreateTask" or "CloseTask" => ToolScopes.Write,
            _ => ToolScopes.Admin,
        };
    }

    private static IEnumerable<McpServerTool> CreateTaskTools(
        TaskToolSurface surface,
        TaskRegistry registry,
        ToolPolicy policy,
        int maxResultChars,
        CliMetrics metrics,
        CliAudit? audit)
    {
        foreach (var descriptor in surface.Tools)
        {
            if (!policy.IsAllowed(descriptor.Name, descriptor.PolicyReadOnly)) continue;

            var function = new TaskScopedAIFunction(
                descriptor.Function, registry, TaskToolCatalog.AddTaskId(descriptor.InputSchema),
                TaskAccess.RequiredScope(descriptor.ReadOnly, descriptor.OpenWorld), metrics, audit);
            McpServerTool tool = McpServerTool.Create(function, new McpServerToolCreateOptions
            {
                ReadOnly = descriptor.ReadOnly,
                Destructive = descriptor.Destructive,
                OpenWorld = descriptor.OpenWorld,
            });
            if (maxResultChars > 0) tool = new CappedMcpServerTool(tool, maxResultChars);
            yield return tool;
        }
    }

    private static async Task<TaskToolSurface> BuildSurfaceAsync(TaskRuntimeOptions options)
    {
        // 放在 workspace 内，避免 MCP 客户端可能替换 TEMP 导致的权限问题；.surface 目录不会被 ListTasks 识别。
        var surfaceDirectory = Path.Combine(
            options.Workspace, TaskLayout.TasksDirectoryName, ".surface");
        Directory.CreateDirectory(surfaceDirectory);
        var temp = Path.Combine(surfaceDirectory, $"surface-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(temp, new TreeDefaultViewModel().Serialize());

            var arguments = new List<string>
            {
                "mcp",
                "--archive", temp,
                "--in-process-execution",
                "--no-run-csv",
            };
            arguments.AddRange(options.Settings.Worker.WorkerHostArguments);

            var templateOptions = CliOptions.Parse([.. arguments]);
            var host = WorkflowSessionHost.Create(templateOptions);
            try
            {
                return TaskToolCatalog.Build(host);
            }
            finally
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            try { File.Delete(temp); } catch { /* temp file cleanup */ }
        }
    }

    private static async Task RunHttpAsync(
        TaskRuntimeOptions options,
        IReadOnlyList<McpServerTool> management,
        IReadOnlyList<McpServerTool> taskTools,
        CliMetrics metrics,
        TaskStore store,
        TaskRegistry registry,
        CliAudit? audit,
        CancellationToken cancellationToken)
    {
        using var credentials = await CredentialStore.CreateAsync(options.HostOptions, cancellationToken)
            .ConfigureAwait(false);
        var trustedProxies = TrustedProxySet.Parse(options.HostOptions.HttpTrustedProxies);
        var certificateProvider = options.HostOptions.HttpUsesHttps
            ? new ReloadingCertificateProvider(options.HostOptions)
            : null;
        var scheme = certificateProvider is null ? "http" : "https";
        var readiness = new ReadinessState();
        var failureLimiter = new AuthFailureLimiter(
            options.HostOptions.HttpAuthMaxFailures,
            TimeSpan.FromSeconds(options.HostOptions.HttpAuthFailureWindowSeconds));

        if (options.HostOptions.HttpTokenArgumentSupplied)
        {
            CliLog.Warn(
                "http.token-on-command-line",
                "--http-token is visible in the process list; prefer --http-token-file or VELOXDEV_MCP_TOKEN.");
        }

        if (options.HostOptions.HttpCertPasswordArgumentSupplied)
        {
            CliLog.Warn(
                "http.cert-password-on-command-line",
                "--http-cert-password is visible in the process list; prefer --http-cert-password-file or VELOXDEV_HTTP_CERT_PASSWORD.");
        }

        Console.Error.WriteLine(
            $"VeloxDev.Cli task MCP: {scheme}://{FormatHost(options.HostOptions.HttpHost)}:{options.HostOptions.HttpPort}/");

        if (certificateProvider is null)
        {
            await using var app = BuildHttpApplication(
                options, management, taskTools, metrics, store, registry, audit,
                credentials, trustedProxies, readiness, failureLimiter, certificate: null);
            app.Lifetime.ApplicationStopping.Register(() => readiness.Ready = false);
            await app.RunAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // Kestrel 的 ServerCertificateSelector 不携带 ServerCertificateChain；证书链需要静态证书，
        // 证书轮换时重建监听器并保留进程内的任务与审计状态。
        while (!cancellationToken.IsCancellationRequested)
        {
            var bundle = certificateProvider.Snapshot();
            await using var app = BuildHttpApplication(
                options, management, taskTools, metrics, store, registry, audit,
                credentials, trustedProxies, readiness, failureLimiter, bundle);
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            readiness.Ready = true;
            app.Lifetime.ApplicationStopping.Register(() => readiness.Ready = false);

            using var iteration = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var shutdown = app.WaitForShutdownAsync(iteration.Token);
            var changed = certificateProvider.WaitForChangeAsync(bundle.Stamp, iteration.Token);
            var completed = await Task.WhenAny(shutdown, changed).ConfigureAwait(false);
            if (completed == changed && !cancellationToken.IsCancellationRequested)
            {
                CliLog.Info("http.certificate-reloaded", "The HTTP server certificate was reloaded; restarting the HTTPS listener.");
                iteration.Cancel();
                await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
                try { await shutdown.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                continue;
            }

            iteration.Cancel();
            try { await shutdown.ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            break;
        }
    }

    private static WebApplication BuildHttpApplication(
        TaskRuntimeOptions options,
        IReadOnlyList<McpServerTool> management,
        IReadOnlyList<McpServerTool> taskTools,
        CliMetrics metrics,
        TaskStore store,
        TaskRegistry registry,
        CliAudit? audit,
        CredentialStore credentials,
        TrustedProxySet trustedProxies,
        ReadinessState readiness,
        AuthFailureLimiter failureLimiter,
        CertificateBundle? certificate)
    {
        var scheme = certificate is null ? "http" : "https";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(
            $"{scheme}://{FormatHost(options.HostOptions.HttpHost)}:{options.HostOptions.HttpPort}");
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = options.HostOptions.HttpMaxBodyBytes;
            if (certificate is not null)
            {
                kestrel.ConfigureHttpsDefaults(https =>
                {
                    https.ServerCertificate = certificate.Leaf;
                    if (certificate.Chain.Count > 0)
                        https.ServerCertificateChain = certificate.Chain;
                    https.SslProtocols = options.HostOptions.HttpTlsMinVersion == "1.3"
                        ? SslProtocols.Tls13
                        : SslProtocols.Tls12 | SslProtocols.Tls13;
                    if (credentials.RequiresClientCertificate)
                    {
                        https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                        https.ClientCertificateValidation = (cert, chain, errors) =>
                            cert is not null && credentials.ValidateClientCertificate(cert, chain, errors);
                    }
                });
            }
        });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(ToMicrosoftLevel(options.HostOptions.LogLevel));
        builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services.AddRateLimiter(rateLimiter =>
        {
            rateLimiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            if (options.HostOptions.HttpRateLimit > 0)
            {
                rateLimiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    var key = context.Items[HttpHosting.PrincipalItemKey] is CliPrincipal principal
                        ? "p:" + principal.Subject
                        : "ip:" + HttpHosting.ClientIp(context, trustedProxies);
                    return RateLimitPartition.GetFixedWindowLimiter(
                        "mcp:" + key,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = options.HostOptions.HttpRateLimit,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0,
                            AutoReplenishment = true,
                        });
                });
            }
        });

        var version = typeof(TaskMcpHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var mcp = builder.Services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation { Name = "VeloxDev.Cli", Version = version };
                server.ServerInstructions = Instructions;
            })
            .WithHttpTransport();

        mcp.WithTools(management).WithTools(taskTools)
            .WithResources(new TaskResources(store, registry))
            .WithPrompts(new TaskPrompts());

        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            var secure = HttpHosting.IsSecure(context, trustedProxies);
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (secure)
                context.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";

            if (options.HostOptions.StrictSecurity
                && !IsLoopbackHost(options.HostOptions.HttpHost)
                && !HttpHosting.IsPublicPath(context.Request.Path)
                && !secure)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { error = "https_required" });
                return;
            }

            await next();
        });

        app.Use(async (context, next) =>
        {
            if (HttpHosting.IsPublicPath(context.Request.Path))
            {
                await next();
                return;
            }

            var ip = HttpHosting.ClientIp(context, trustedProxies).ToString();
            if (failureLimiter.IsBlocked(ip, out var retryAfter))
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.Headers.RetryAfter =
                    Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                await context.Response.WriteAsJsonAsync(new { error = "too_many_authentication_failures" });
                return;
            }

            var principal = credentials.Authenticate(context, out var reason);
            if (principal is null)
            {
                failureLimiter.Record(ip);
                if (audit is not null)
                {
                    try { audit.AuthFailure(reason, ip, context.Request.Path, context.Request.Method); }
                    catch (Exception ex) { CliLog.Error("audit.write-failed", ex.Message); }
                }

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer realm=\"veloxdev\", error=\"invalid_token\"";
                await context.Response.WriteAsync("Unauthorized. Send Authorization: Bearer <token>.");
                return;
            }

            if (context.Request.Path.Equals("/metrics", StringComparison.OrdinalIgnoreCase)
                && !principal.HasScope(ToolScopes.Read))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "insufficient_scope", required = ToolScopes.Read });
                return;
            }

            failureLimiter.Reset(ip);
            context.Items[HttpHosting.PrincipalItemKey] = principal;
            CliPrincipalContext.Current = principal;
            try
            {
                await next();
            }
            finally
            {
                CliPrincipalContext.Current = null;
            }
        });

        if (options.HostOptions.HttpRateLimit > 0)
            app.UseRateLimiter();

        app.MapGet("/health", () => Results.Json(new { status = "ok" }));
        app.MapGet("/ready", () => readiness.Ready
            ? Results.Json(new { status = "ready" })
            : Results.Json(new { status = "shutting-down" }, statusCode: StatusCodes.Status503ServiceUnavailable));
        app.MapGet("/metrics", () => Results.Text(
            metrics.RenderPrometheus(), "text/plain; version=0.0.4; charset=utf-8"));

        app.MapMcp();
        return app;
    }

    private static bool IsLoopbackHost(string host)
        => host is "127.0.0.1" or "::1" or "[::1]"
           || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);

    private static string FormatHost(string host)
        => host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    private static LogLevel ToMicrosoftLevel(CliLogLevel level) => level switch
    {
        CliLogLevel.Trace => LogLevel.Trace,
        CliLogLevel.Debug => LogLevel.Debug,
        CliLogLevel.Info => LogLevel.Information,
        CliLogLevel.Warn => LogLevel.Warning,
        CliLogLevel.Error => LogLevel.Error,
        _ => LogLevel.Warning,
    };
}

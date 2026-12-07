using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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

        var management = ToolRegistrar.Create(admin, policy);
        var taskTools = CreateTaskTools(surface, registry, policy, options.HostOptions.MaxResultChars, metrics)
            .ToArray();

        if (options.HostOptions.Http)
        {
            await RunHttpAsync(options, management, taskTools, metrics, store, registry, cancellationToken)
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

    private static IEnumerable<McpServerTool> CreateTaskTools(
        TaskToolSurface surface,
        TaskRegistry registry,
        ToolPolicy policy,
        int maxResultChars,
        CliMetrics metrics)
    {
        foreach (var descriptor in surface.Tools)
        {
            if (!policy.IsAllowed(descriptor.Name, descriptor.PolicyReadOnly)) continue;

            var function = new TaskScopedAIFunction(
                descriptor.Function, registry, TaskToolCatalog.AddTaskId(descriptor.InputSchema), metrics);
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
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.HostOptions.HttpToken))
            throw new CliUsageException("--http requires a bearer token.");

        var certificate = HttpHosting.LoadCertificate(options.HostOptions);
        var scheme = certificate is null ? "http" : "https";

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(
            $"{scheme}://{FormatHost(options.HostOptions.HttpHost)}:{options.HostOptions.HttpPort}");
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = options.HostOptions.HttpMaxBodyBytes;
            if (certificate is not null)
                kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate);
        });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(ToMicrosoftLevel(options.HostOptions.LogLevel));
        builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

        if (options.HostOptions.HttpRateLimit > 0)
        {
            builder.Services.AddRateLimiter(rateLimiter =>
            {
                rateLimiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                rateLimiter.AddPolicy("mcp", context => RateLimitPartition.GetFixedWindowLimiter(
                    HttpHosting.RemoteIp(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = options.HostOptions.HttpRateLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }));
            });
        }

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
        var readiness = new ReadinessState();
        app.Lifetime.ApplicationStopping.Register(() => readiness.Ready = false);

        if (options.HostOptions.HttpRateLimit > 0)
            app.UseRateLimiter();

        var expected = Encoding.UTF8.GetBytes("Bearer " + options.HostOptions.HttpToken);
        app.Use(async (context, next) =>
        {
            if (HttpHosting.IsPublicPath(context.Request.Path))
            {
                await next();
                return;
            }

            var actual = Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString());
            if (actual.Length != expected.Length ||
                !CryptographicOperations.FixedTimeEquals(actual, expected))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await context.Response.WriteAsync("Unauthorized. Send Authorization: Bearer <token>.");
                return;
            }

            await next();
        });

        app.MapGet("/health", () => Results.Json(new { status = "ok" }));
        app.MapGet("/ready", () => readiness.Ready
            ? Results.Json(new { status = "ready" })
            : Results.Json(new { status = "shutting-down" }, statusCode: StatusCodes.Status503ServiceUnavailable));
        app.MapGet("/metrics", () => Results.Text(
            metrics.RenderPrometheus(), "text/plain; version=0.0.4; charset=utf-8"));

        var mcpEndpoint = app.MapMcp();
        if (options.HostOptions.HttpRateLimit > 0)
            mcpEndpoint.RequireRateLimiting("mcp");

        if (options.HostOptions.HttpTokenArgumentSupplied)
        {
            CliLog.Warn(
                "http.token-on-command-line",
                "--http-token is visible in the process list; prefer --http-token-file or VELOXDEV_MCP_TOKEN.");
        }

        Console.Error.WriteLine(
            $"VeloxDev.Cli task MCP: {scheme}://{FormatHost(options.HostOptions.HttpHost)}:{options.HostOptions.HttpPort}/");
        await app.RunAsync(cancellationToken).ConfigureAwait(false);
    }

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

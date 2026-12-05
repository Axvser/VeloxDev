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

namespace VeloxDev.Cli;

/// <summary>
/// The stdio MCP host. Logging is routed to standard error because standard output carries the protocol.
/// </summary>
internal static class McpHost
{
    public static async Task RunAsync(CliOptions options, CancellationToken cancellationToken = default)
    {
        if (options.Http)
        {
            await RunHttpAsync(options, cancellationToken);
            return;
        }

        await using var host = WorkflowSessionHost.Create(options);
        await using var jobs = new WorkerJobRegistry();
        await using var worker = host.Current.ExecutionEnabled && !host.Current.InProcessExecution
            ? new WorkerControlClient(options)
            : null;
        var session = host.Current;

        var builder = Host.CreateApplicationBuilder();

        // Hosting's default console logger writes to stdout, which would corrupt the JSON-RPC stream. Every
        // log line, including the SDK's own, goes to stderr instead.
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(ToMicrosoftLevel(options.LogLevel));
        builder.Logging.AddConsole(console =>
            console.LogToStandardErrorThreshold = LogLevel.Trace);

        var version = typeof(McpHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";

        var mcp = builder.Services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation { Name = "VeloxDev.Cli", Version = version };
                server.ServerInstructions = session.BuildInstructions();
            })
            .WithStdioServerTransport();

        RegisterTools(mcp, host, session, jobs, worker)
            .WithResources(new SessionResources(host))
            .WithPrompts(new SessionPrompts(host));

        await builder.Build().RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Registers the session tools and the hand-written tool classes through one policy, so the advertised list and
    /// the invocation gate cannot disagree. Execution/worker surfaces are categorically non-read-only.
    /// </summary>
    private static IMcpServerBuilder RegisterTools(
        IMcpServerBuilder mcp, WorkflowSessionHost host, WorkflowSession session,
        WorkerJobRegistry jobs, WorkerControlClient? worker)
    {
        var policy = host.Policy;
        mcp.WithTools(Cap(session.CreateMcpTools(host), host));
        mcp.WithTools(Cap(ToolRegistrar.Create(new ArchiveTools(host, worker), policy), host));

        if (session.ExecutionEnabled)
            mcp.WithTools(Record(Cap(ToolRegistrar.Create(new RedirectTools(host), policy, _ => false), host), host));
        if (session.ExecutionEnabled && !session.InProcessExecution)
            mcp.WithTools(Record(Cap(ToolRegistrar.Create(new ExecutionTools(host, jobs), policy, _ => false), host), host));
        if (worker is not null)
            mcp.WithTools(Record(Cap(ToolRegistrar.Create(new WorkerHandleTools(worker, host), policy, _ => false), host), host));
        if (host.MetricsEnabled)
            mcp.WithTools(Record(Cap(ToolRegistrar.Create(new MetricsTools(host), policy), host), host));

        return mcp;
    }

    // These surfaces record themselves neither in the native wrapper nor in ArchiveTools, so measure them here.
    private static IReadOnlyList<McpServerTool> Record(
        IReadOnlyList<McpServerTool> tools, WorkflowSessionHost host)
        => [.. tools.Select(tool => new RecordedMcpServerTool(tool, host))];

    // The outermost CLI guarantee: no tool result reaches the client larger than --max-result-chars.
    private static IReadOnlyList<McpServerTool> Cap(
        IReadOnlyList<McpServerTool> tools, WorkflowSessionHost host)
        => host.MaxResultChars <= 0
            ? tools
            : [.. tools.Select(tool => new CappedMcpServerTool(tool, host.MaxResultChars))];

    private static async Task RunHttpAsync(CliOptions options, CancellationToken cancellationToken)
    {
        await using var host = WorkflowSessionHost.Create(options);
        await using var jobs = new WorkerJobRegistry();
        await using var worker = host.Current.ExecutionEnabled && !host.Current.InProcessExecution
            ? new WorkerControlClient(options)
            : null;
        var session = host.Current;

        var certificate = HttpHosting.LoadCertificate(options);
        var scheme = certificate is null ? "http" : "https";

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"{scheme}://{FormatHost(options.HttpHost)}:{options.HttpPort}");
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = options.HttpMaxBodyBytes;
            if (certificate is not null)
                kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate);
        });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(ToMicrosoftLevel(options.LogLevel));
        builder.Logging.AddConsole(console =>
            console.LogToStandardErrorThreshold = LogLevel.Trace);

        if (options.HttpRateLimit > 0)
        {
            builder.Services.AddRateLimiter(rateLimiter =>
            {
                rateLimiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                rateLimiter.AddPolicy("mcp", context => RateLimitPartition.GetFixedWindowLimiter(
                    HttpHosting.RemoteIp(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = options.HttpRateLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }));
            });
        }

        var version = typeof(McpHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var mcp = builder.Services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation { Name = "VeloxDev.Cli", Version = version };
                server.ServerInstructions = session.BuildInstructions();
            })
            .WithHttpTransport();

        RegisterTools(mcp, host, session, jobs, worker)
            .WithResources(new SessionResources(host))
            .WithPrompts(new SessionPrompts(host));

        var app = builder.Build();
        var readiness = new ReadinessState();
        app.Lifetime.ApplicationStopping.Register(() => readiness.Ready = false);

        if (options.HttpRateLimit > 0)
            app.UseRateLimiter();

        var expected = Encoding.UTF8.GetBytes("Bearer " + options.HttpToken);
        app.Use(async (context, next) =>
        {
            // Liveness and readiness stay open so a container/orchestrator can probe a bound non-loopback host.
            // They expose no archive data; everything else, including /metrics, needs the token.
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
            host.Metrics.RenderPrometheus(), "text/plain; version=0.0.4; charset=utf-8"));

        var mcpEndpoint = app.MapMcp();
        if (options.HttpRateLimit > 0)
            mcpEndpoint.RequireRateLimiting("mcp");

        if (options.HttpTokenSource == HttpTokenSource.Argument)
            CliLog.Warn(
                "http.token-on-command-line",
                "--http-token is visible in the process list; prefer --http-token-file or VELOXDEV_MCP_TOKEN.");

        Console.Error.WriteLine($"VeloxDev.Cli HTTP MCP: {scheme}://{FormatHost(options.HttpHost)}:{options.HttpPort}/");
        await app.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    // A raw IPv6 literal needs brackets in a URL; a plain host name or IPv4 address does not.
    private static string FormatHost(string host)
        => host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal)
            ? $"[{host}]"
            : host;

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

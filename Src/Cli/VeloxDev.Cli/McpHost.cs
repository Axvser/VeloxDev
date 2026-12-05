using System.Security.Cryptography;
using System.Text;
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
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddConsole(console =>
            console.LogToStandardErrorThreshold = LogLevel.Trace);

        var tools = session.CreateMcpTools(host);
        var version = typeof(McpHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";

        var mcp = builder.Services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation { Name = "VeloxDev.Cli", Version = version };
                server.ServerInstructions = session.BuildInstructions();
            })
            .WithStdioServerTransport()
            .WithTools(tools)
            .WithTools(new ArchiveTools(host, worker))
            .WithResources(new SessionResources(host))
            .WithPrompts(new SessionPrompts(host));

        if (session.ExecutionEnabled)
            mcp.WithTools(new RedirectTools(host));
        if (session.ExecutionEnabled && !session.InProcessExecution)
            mcp.WithTools(new ExecutionTools(host, jobs));
        if (worker is not null)
            mcp.WithTools(new WorkerHandleTools(worker, host));

        await builder.Build().RunAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task RunHttpAsync(CliOptions options, CancellationToken cancellationToken)
    {
        await using var host = WorkflowSessionHost.Create(options);
        await using var jobs = new WorkerJobRegistry();
        await using var worker = host.Current.ExecutionEnabled && !host.Current.InProcessExecution
            ? new WorkerControlClient(options)
            : null;
        var session = host.Current;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{options.HttpPort}");
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddConsole(console =>
            console.LogToStandardErrorThreshold = LogLevel.Trace);

        var version = typeof(McpHost).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var mcp = builder.Services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation { Name = "VeloxDev.Cli", Version = version };
                server.ServerInstructions = session.BuildInstructions();
            })
            .WithHttpTransport()
            .WithTools(session.CreateMcpTools(host))
            .WithTools(new ArchiveTools(host, worker))
            .WithResources(new SessionResources(host))
            .WithPrompts(new SessionPrompts(host));

        if (session.ExecutionEnabled)
            mcp.WithTools(new RedirectTools(host));
        if (session.ExecutionEnabled && !session.InProcessExecution)
            mcp.WithTools(new ExecutionTools(host, jobs));
        if (worker is not null)
            mcp.WithTools(new WorkerHandleTools(worker, host));

        var app = builder.Build();
        var expected = Encoding.UTF8.GetBytes("Bearer " + options.HttpToken);
        app.Use(async (context, next) =>
        {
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
        app.MapMcp();

        Console.Error.WriteLine($"VeloxDev.Cli HTTP MCP: http://127.0.0.1:{options.HttpPort}/");
        await app.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}

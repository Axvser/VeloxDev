using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Cli;
using VeloxDev.Serialization;

// Without this, Windows consoles render non-ASCII log lines and help text in the active code page. The MCP
// transport is UTF-8 on the wire; the writer's encoding is only relevant to Console.Out, which MCP mode does
// not use for protocol messages.
Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

try
{
    if (args.Length > 0 && string.Equals(args[0], "worker", StringComparison.Ordinal))
        return await WorkerControlServer.RunAsync(args);

    // 只有真正的命令才读取启动配置：--help / --version / 未知命令不应被坏配置挡住。
    var config = !IsHelpOrVersion(args) && IsKnownCommand(args) ? CliConfigLoader.Load(args) : null;
    var options = CliOptions.Parse(args, config);
    CliLog.Configure(options.LogLevel, options.LogJson);

    if (options.ConfigFiles.Count > 0)
        CliLog.Debug("config.loaded", "startup config loaded",
            ("files", string.Join("; ", options.ConfigFiles)));

    // 未信任的项目配置被丢掉危险键时必须让操作者看见，而不是静默降级。
    foreach (var warning in options.ProjectConfig.Warnings)
        CliLog.Warn("config.untrusted-project", warning, ("file", options.ProjectConfig.File));

    if (options.ShowVersion)
    {
        Console.Out.WriteLine(InformationVersion());
        return 0;
    }

    if (options.ShowHelp)
    {
        Console.Out.WriteLine(CliOptions.Usage);
        return 0;
    }

    if (options.InProcessExecution)
        CliLog.Warn("execution.in-process", "--in-process-execution is a debug/controlled-host mode; a crashing node takes the server down. Use the isolated worker default for untrusted nodes.");

    if (options.Mode == "init")
        return InitCommand.Run(options);

    if (options.Mode == "doctor")
        return DoctorCommand.Run(options);

    if (options.Mode == "run")
        return await RunOnceAsync(options);

    await McpHost.RunAsync(options);
    return 0;
}
catch (CliUsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(CliOptions.Usage);
    return 2;
}
catch (Exception ex)
{
    CliLog.Error("cli.failed", ex.Message, ("cause", ex.InnerException?.Message));
    return 1;
}

/// <summary>
/// One-shot terminal/CI execution. The MCP server is the long-lived entry; this exists so a human or CI can run
/// the same archive without a client, and so the execution path can be tested without a protocol.
/// </summary>
static async Task<int> RunOnceAsync(CliOptions options)
{
    await using var session = WorkflowSession.Create(options, forceExecution: true);

    var toolName = options.NodeResult ? "GetNodeResult" : "RunCompiledWorkflow";
    var tool = session.Toolkit.CreateTools(WorkflowToolCategory.Execution)
        .OfType<AIFunction>()
        .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"{toolName} is not available on this toolkit.");

    var arguments = new AIFunctionArguments
    {
        [options.NodeResult ? "nodeIndex" : "startNodeIndex"] = options.StartNode!.Value,
    };
    if (options.Seed is not null) arguments["seed"] = options.Seed;
    if (options.TimeoutMs is { } timeout) arguments["timeoutMs"] = timeout;

    var result = await tool.InvokeAsync(arguments).ConfigureAwait(false);
    var text = result?.ToString() ?? string.Empty;

    var outputWritten = true;
    if (!string.IsNullOrWhiteSpace(options.OutputTree))
    {
        try
        {
            var state = System.IO.Path.GetFullPath(options.OutputTree);
            WorkspaceRule.Ensure(session.Workspace, state, "Output tree");
            var directory = System.IO.Path.GetDirectoryName(state);
            if (!string.IsNullOrEmpty(directory)) System.IO.Directory.CreateDirectory(directory);
            System.IO.File.WriteAllText(state, session.Scope.Tree.Serialize());
            text = WithStateFile(text, state);
        }
        catch (Exception ex)
        {
            // The run itself may have succeeded, but the caller asked for an artifact it did not get. Exit non-zero
            // and say so in the result: a CI job cannot be expected to parse stderr to notice a missing state file.
            outputWritten = false;
            CliLog.Error("output-tree.write-failed", "the post-run tree could not be written: " + ex.Message);
            text = WithStateFileError(text, ex.Message);
        }
    }

    Console.Out.WriteLine(text);

    return IsOk(text) && outputWritten ? 0 : 1;
}

/// <summary>Adds the state path to a successful run result without changing any field the library produced.</summary>
static string WithStateFile(string text, string statePath)
{
    try
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject result)
        {
            result["stateFile"] = statePath;
            return result.ToJsonString();
        }
    }
    catch (JsonException)
    {
        // A non-JSON answer stays exactly as it was; stderr already explains any write failure.
    }

    return text;
}

/// <summary>Names the failed output artifact in the result so a caller can tell "run ok, state missing" apart.</summary>
static string WithStateFileError(string text, string message)
{
    try
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject result)
        {
            result["stateFileError"] = message;
            return result.ToJsonString();
        }
    }
    catch (JsonException)
    {
        // A non-JSON answer stays exactly as it was; stderr already explains the failure.
    }

    return text;
}

static bool IsOk(string text)
{
    try
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty("status", out var status)
            && string.Equals(status.GetString(), "ok", StringComparison.Ordinal);
    }
    catch (JsonException)
    {
        return false;
    }
}

// 配置发现只对真正的命令运行；帮助、版本和未知命令保持原有的快速失败行为。
static bool IsKnownCommand(string[] args)
    => args.Length > 0 && args[0] is "mcp" or "run" or "init" or "doctor";

// 帮助/版本请求出现在任意位置都不读配置：坏配置不能挡住 `veloxdev mcp --help`。
static bool IsHelpOrVersion(string[] args)
    => args.Length == 0
       || args[0] is "--help" or "-h" or "help" or "--version" or "-v" or "version"
       || args.Any(argument => argument is "--help" or "-h" or "--version" or "-v");

/// <summary>The version a package/release reports, including the SourceLink commit suffix when present.</summary>
static string InformationVersion()
{
    var assembly = typeof(CliOptions).Assembly;
    return assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        is [System.Reflection.AssemblyInformationalVersionAttribute { InformationalVersion: { Length: > 0 } informational }, ..]
        ? informational
        : assembly.GetName().Version?.ToString() ?? "0.0.0";
}

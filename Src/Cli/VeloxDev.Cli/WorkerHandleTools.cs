using System.ComponentModel;
using ModelContextProtocol.Server;

namespace VeloxDev.Cli;

/// <summary>
/// The in-process handle vocabulary, proxied to the isolated worker. The MCP server never runs node code, but a
/// client still gets Start/Continue/Pause/Resume/Stop/Status/List with the same names and arguments.
/// </summary>
[McpServerToolType]
internal sealed class WorkerHandleTools(WorkerControlClient worker, WorkflowSessionHost host)
{
    [McpServerTool(Name = "StartCompiledWorkflow", Destructive = true, OpenWorld = true)]
    [Description("Starts a compiled workflow run in an isolated worker and returns a handle at once. The handle is what PauseCompiledRun / ResumeCompiledRun / StopCompiledRun / GetCompiledRunStatus take.")]
    public Task<string> StartCompiledWorkflow(
        [Description("Node index of the compile entry point (usually a controller).")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session.")] string? seed = null,
        CancellationToken cancellationToken = default)
        => worker.StartAsync(host, startNodeIndex, seed, resume: false, cancellationToken);

    [McpServerTool(Name = "ContinueCompiledWorkflow", Destructive = true, OpenWorld = true)]
    [Description("Starts a run that carries on from the worker's checkpoint store. Requires --checkpoint-file so the place survives the worker.")]
    public Task<string> ContinueCompiledWorkflow(
        [Description("Node index of the compile entry point (the same graph the checkpoint was taken over).")] int startNodeIndex,
        [Description("Optional seed payload injected into the runtime session.")] string? seed = null,
        CancellationToken cancellationToken = default)
        => worker.StartAsync(host, startNodeIndex, seed, resume: true, cancellationToken);

    [McpServerTool(Name = "ExecuteNode", Destructive = true, OpenWorld = true)]
    [Description("Runs a node's ReceiveCommand inside the isolated worker's snapshot. The result carries a stateFile with the post-execution tree; adopt it with LoadArchive to keep the changes. The live graph is not modified. Requires --allow-execution.")]
    public Task<string> ExecuteNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter (becomes ITaskContext.Data, nullable).")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => worker.ExecuteNodeAsync(host, nodeIndex, parameter, timeoutMs, cancellationToken);

    [McpServerTool(Name = "ExecuteNodes", Destructive = true, OpenWorld = true)]
    [Description("Runs ReceiveCommand on several nodes inside the isolated worker's snapshot. The result carries a stateFile with the post-execution tree; adopt it with LoadArchive to keep the changes. Requires --allow-execution.")]
    public Task<string> ExecuteNodes(
        [Description("JSON array of node indices, e.g. [0,1,2].")] string nodeIndicesJson,
        [Description("Optional parameter passed to each ReceiveCommand.")] string? parameter = null,
        [Description("Optional per-node timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => worker.ExecuteNodesAsync(host, nodeIndicesJson, parameter, timeoutMs, cancellationToken);

    [McpServerTool(Name = "BroadcastNode", Destructive = true, OpenWorld = true)]
    [Description("Runs a node's BroadcastCommand inside the isolated worker's snapshot. The result carries a stateFile with the post-execution tree; adopt it with LoadArchive to keep the changes. Requires --allow-execution.")]
    public Task<string> BroadcastNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter.")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => worker.BroadcastNodeAsync(host, nodeIndex, parameter, timeoutMs, cancellationToken);

    [McpServerTool(Name = "ReverseBroadcastNode", Destructive = true, OpenWorld = true)]
    [Description("Runs a node's ReverseBroadcastCommand inside the isolated worker's snapshot. The result carries a stateFile with the post-execution tree; adopt it with LoadArchive to keep the changes. Requires --allow-execution.")]
    public Task<string> ReverseBroadcastNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter.")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
        => worker.ReverseBroadcastNodeAsync(host, nodeIndex, parameter, timeoutMs, cancellationToken);

    [McpServerTool(Name = "GetCompiledRunStatus", ReadOnly = true)]
    [Description("Reports an isolated run: isRunning, runStatus, outcome, isPaused, attempts, data, failures, logs and logFile. A payload over maxDataChars comes back as {status:'truncated', dataOffset, maxChars, totalLength, hash, chunk, nextOffset}; pass nextOffset back as dataOffset until nextOffset is null and concatenate the chunks.")]
    public Task<string> GetCompiledRunStatus(
        [Description("The handle returned by StartCompiledWorkflow / ContinueCompiledWorkflow.")] string handle,
        [Description("Maximum characters of the final data payload per reply. 0 = no cap.")] int maxDataChars = 16384,
        [Description("UTF-16 character offset into the canonical data payload. Default 0; pass the reply's nextOffset to continue.")] int dataOffset = 0,
        CancellationToken cancellationToken = default)
        => worker.StatusAsync(handle, maxDataChars, dataOffset, cancellationToken);

    [McpServerTool(Name = "PauseCompiledRun", Destructive = true)]
    [Description("Holds an isolated run at its next node boundary.")]
    public Task<string> PauseCompiledRun(
        [Description("The run handle.")] string handle,
        CancellationToken cancellationToken = default)
        => worker.PauseAsync(handle, cancellationToken);

    [McpServerTool(Name = "ResumeCompiledRun", Destructive = true)]
    [Description("Releases a held isolated run.")]
    public Task<string> ResumeCompiledRun(
        [Description("The run handle.")] string handle,
        CancellationToken cancellationToken = default)
        => worker.ResumeAsync(handle, cancellationToken);

    [McpServerTool(Name = "StopCompiledRun", Destructive = true)]
    [Description("Stops an isolated run at the current node boundary; the checkpoint remains available for Continue.")]
    public Task<string> StopCompiledRun(
        [Description("The run handle.")] string handle,
        CancellationToken cancellationToken = default)
        => worker.StopAsync(handle, cancellationToken);

    [McpServerTool(Name = "ListCompiledRuns", ReadOnly = true)]
    [Description("Lists every live run handle in the isolated worker.")]
    public Task<string> ListCompiledRuns(CancellationToken cancellationToken = default)
        => worker.ListAsync(cancellationToken);
}

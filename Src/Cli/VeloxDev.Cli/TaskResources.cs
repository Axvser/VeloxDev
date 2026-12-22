using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli;

/// <summary>Read-only workspace context for clients that prefer resources to a tool call.</summary>
[McpServerResourceType]
internal sealed class TaskResources(TaskStore store, TaskRegistry registry)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [McpServerResource(
        UriTemplate = "veloxdev://workspace/info",
        Name = "WorkspaceInfo",
        MimeType = "application/json")]
    [Description("The task workspace, tool-surface hash and scan warnings. Task details are returned by the ListTasks tool.")]
    public string Workspace()
    {
        var scan = store.List();
        var principal = CliPrincipalContext.Effective;
        var visible = scan.Tasks.Where(task => CanSee(principal, task)).ToArray();
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            workspace = store.Workspace,
            tasksDirectory = store.TasksRoot,
            toolSurfaceHash = registry.Surface.Hash,
            taskCount = visible.Length,
            warnings = scan.Warnings,
        }, Json);
    }

    [McpServerResource(
        UriTemplate = "veloxdev://tasks",
        Name = "Tasks",
        MimeType = "application/json")]
    [Description("The current task summaries, newest first. Use ListTasks for paging and description search.")]
    public string Tasks()
    {
        var scan = store.List();
        var principal = CliPrincipalContext.Effective;
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            tasks = scan.Tasks.Where(task => CanSee(principal, task)).ToArray(),
            warnings = scan.Warnings,
        }, Json);
    }

    private static bool CanSee(CliPrincipal principal, TaskSummary task)
        => string.IsNullOrEmpty(task.Owner)
           || string.Equals(task.Owner, principal.Subject, StringComparison.Ordinal)
           || principal.HasScope(ToolScopes.Admin);
}

/// <summary>The operator prompt carrying the task workflow rules.</summary>
[McpServerPromptType]
internal sealed class TaskPrompts
{
    [McpServerPrompt(Name = "workflow-task-operator")]
    [Description("Instructions for operating a VeloxDev task workspace: create/list, pass taskId, save, close, recover.")]
    public static string WorkflowOperator() => TaskMcpHost.Instructions;
}

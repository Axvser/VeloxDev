using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

/// <summary>The management half of the static task surface; no task worker is involved.</summary>
/// <remarks>
/// Task creation may import an archive and its assemblies, but it never grants execution or commands from the
/// imported manifest. Those remain host-level flags so the tool surface cannot change from task to task.
/// </remarks>
[McpServerToolType]
internal sealed class TaskAdminTools(
    TaskStore store,
    TaskRegistry registry,
    TaskRuntimeSettings settings,
    PluginTrustPolicy trust)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    [McpServerTool(Name = "WorkspaceInfo", ReadOnly = true)]
    [Description("Reports the task workspace: root, tool-surface hash, sandbox backend, worker limits and any damaged task metadata found by the scan. Call this first when a call is rejected or the task list looks incomplete.")]
    public string WorkspaceInfo()
    {
        var scan = store.List();
        var principal = CliPrincipalContext.Effective;
        var visible = scan.Tasks.Where(task => CanSee(principal, task)).ToArray();
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            workspace = store.Workspace,
            tasksDirectory = store.TasksRoot,
            taskCount = visible.Length,
            warnings = scan.Warnings,
            toolSurfaceHash = registry.Surface.Hash,
            maxTasks = settings.MaxTasks,
            maxWorkers = settings.Worker.MaxWorkers,
            sandbox = settings.Worker.Sandbox.ToString(),
            dockerImage = settings.Worker.DockerImage,
            limits = settings.Worker.Limits,
            importRoots = settings.ImportRoots,
        }, Json);
    }

    [McpServerTool(Name = "ListTasks", ReadOnly = true)]
    [Description("Lists tasks by scanning each task directory's .task.json. The optional query is a case-insensitive substring of the description; results are ordered newest first. Use the returned id as the required taskId on every task-scoped tool.")]
    public string ListTasks(
        [Description("Optional case-insensitive substring of the task description.")] string? query = null,
        [Description("Number of tasks to skip. Default 0.")] int offset = 0,
        [Description("Maximum tasks to return. Default 50; maximum 200.")] int limit = 50)
    {
        var scan = store.List();
        var principal = CliPrincipalContext.Effective;
        IEnumerable<TaskSummary> tasks = scan.Tasks.Where(task => CanSee(principal, task));
        if (!string.IsNullOrWhiteSpace(query))
        {
            tasks = tasks.Where(task =>
                task.Description.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        var boundedLimit = Math.Clamp(limit, 1, 200);
        var filtered = tasks.ToArray();
        var page = filtered.Skip(Math.Max(0, offset)).Take(boundedLimit).ToArray();
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            total = filtered.Length,
            offset = Math.Max(0, offset),
            limit = boundedLimit,
            tasks = page,
            warnings = scan.Warnings,
        }, Json);
    }

    [McpServerTool(Name = "CreateTask", Destructive = true)]
    [Description("Creates a task directory and, when sourceArchive is supplied, copies the archive and its assemblies into it. Later calls pass the returned id as taskId. The imported manifest never grants execution or component commands; those are host-level flags.")]
    public string CreateTask(
        [Description("Human-facing description; the only searchable field.")] string description,
        [Description("Optional idempotency key. A second call with the same key returns the existing task.")] string? requestId = null,
        [Description("Optional archive path inside the workspace or an import root. Omit for an empty TreeDefaultViewModel.")] string? sourceArchive = null,
        [Description("Optional manifest path; defaults to the archive's .manifest.json sidecar.")] string? manifest = null,
        [Description("Optional extra dependency assembly paths inside the workspace or an import root.")] string[]? assemblies = null,
        [Description("Optional concrete tree type; overrides the manifest rootType.")] string? rootType = null)
    {
        try
        {
            var principal = CliPrincipalContext.Effective;
            var owner = CliPrincipalContext.Current is null ? null : principal.Subject;
            if (!string.IsNullOrWhiteSpace(requestId) &&
                store.FindByRequestId(requestId.Trim()) is { } existing)
            {
                if (!string.IsNullOrEmpty(existing.Owner)
                    && !string.Equals(existing.Owner, principal.Subject, StringComparison.Ordinal)
                    && !principal.HasScope(ToolScopes.Admin))
                    return Error($"Principal '{principal.Subject}' cannot reuse requestId of another task.");

                return JsonSerializer.Serialize(new
                {
                    status = "ok",
                    task = existing,
                    state = registry.DescribeState(existing.Id),
                    idempotent = true,
                }, Json);
            }

            if (store.List().Tasks.Count >= settings.MaxTasks)
                return Error($"The workspace already contains the maximum of {settings.MaxTasks} tasks.");

            WorkflowArchive? imported = null;
            if (!string.IsNullOrWhiteSpace(sourceArchive))
                imported = WorkflowArchive.Load(ResolveSource(sourceArchive), ResolveOptional(manifest));

            var effectiveRootType = rootType ?? imported?.ManifestRootType;
            var archiveJson = imported?.Json ?? new TreeDefaultViewModel().Serialize();
            var skeletonManifest = JsonSerializer.Serialize(new
            {
                assemblies = Array.Empty<string>(),
                packages = Array.Empty<object>(),
                rootType = effectiveRootType,
                allowExecution = false,
                allowedCommands = Array.Empty<string>(),
            }, Json);

            var (metadata, created) = store.CreateOrGet(
                description, requestId, archiveJson, skeletonManifest, effectiveRootType, owner);
            if (!created)
            {
                return JsonSerializer.Serialize(new
                {
                    status = "ok",
                    task = metadata,
                    state = registry.DescribeState(metadata.Id),
                    idempotent = true,
                }, Json);
            }

            var importAssemblies = (imported?.Assemblies ?? [])
                .Concat(assemblies ?? [])
                .Select(ResolveSource)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            // 信任在“复制进任务”之前决定；worker 只加载已通过校验、且由元数据哈希固定的副本。
            foreach (var assembly in importAssemblies)
                trust.Enforce(assembly);

            if (!string.IsNullOrWhiteSpace(sourceArchive) || importAssemblies.Length > 0)
            {
                try
                {
                    metadata = TaskImporter.Import(store, metadata.Id, new TaskImportRequest(
                        imported is not null ? ResolveSource(sourceArchive!) : store.ArchivePath(metadata.Id),
                        importAssemblies,
                        imported?.Packages.Select(package => new TaskPackage(
                            package.Id, package.Version, package.TargetFramework, package.Sha256,
                            package.RequireSignature)).ToArray() ?? [],
                        effectiveRootType,
                        AllowExecution: false,
                        AllowedCommands: [],
                        SourceRoots: SourceRoots()));
                }
                catch
                {
                    try { store.Delete(metadata.Id, permanently: true); } catch { /* best effort */ }
                    throw;
                }
            }

            return JsonSerializer.Serialize(new
            {
                status = "ok",
                task = metadata,
                state = registry.DescribeState(metadata.Id),
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "DescribeTask", ReadOnly = true)]
    [Description("Returns one task's persistent metadata plus its live worker state (open, closed or faulted). Use it before deciding whether SaveArchive, CloseTask or ResetTask is needed.")]
    public string DescribeTask([Description("Task id.")] string taskId)
    {
        try
        {
            var metadata = store.Read(taskId);
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                task = metadata,
                state = registry.DescribeState(metadata.Id),
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "RenameTask", Destructive = true)]
    [Description("Changes a closed task's description. A task must be closed first; opening it locks its metadata.")]
    public string RenameTask(
        [Description("Task id.")] string taskId,
        [Description("New description.")] string description)
    {
        try
        {
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                task = store.Rename(taskId, description),
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "CloseTask", Destructive = true)]
    [Description("Closes a task's worker. save=true asks the worker to write the in-memory graph to source/workflow.vxwf first; save=false discards unsaved edits.")]
    public async Task<string> CloseTask(
        [Description("Task id.")] string taskId,
        [Description("Save before closing. Default true.")] bool save = true,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await registry.CloseAsync(taskId, save, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                taskId = TaskId.Normalize(taskId),
                saved = save,
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "DeleteTask", Destructive = true)]
    [Description("Closes the task and moves its directory to tasks/.trash. permanently=true deletes the directory instead.")]
    public async Task<string> DeleteTask(
        [Description("Task id.")] string taskId,
        [Description("Delete permanently instead of moving to the trash. Default false.")] bool permanently = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await registry.CloseAsync(taskId, save: false, cancellationToken).ConfigureAwait(false);
            store.Delete(taskId, permanently);
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                taskId = TaskId.Normalize(taskId),
                permanently,
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "ResetTask", Destructive = true)]
    [Description("Clears a faulted task's backoff by killing its worker. The on-disk source is unchanged; the next task-scoped call opens a fresh worker.")]
    public async Task<string> ResetTask(
        [Description("Task id.")] string taskId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await registry.ResetAsync(taskId).ConfigureAwait(false);
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                taskId = TaskId.Normalize(taskId),
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "ImportTaskResources", Destructive = true)]
    [Description("Replaces a closed task's copied archive, assemblies and manifest. The task must be closed; the next open creates a fresh runtime snapshot. The imported manifest never grants execution or component commands.")]
    public string ImportTaskResources(
        [Description("Task id.")] string taskId,
        [Description("Archive path inside the workspace or an import root.")] string sourceArchive,
        [Description("Optional manifest path; defaults to the archive's sidecar.")] string? manifest = null,
        [Description("Optional extra dependency assemblies.")] string[]? assemblies = null,
        [Description("Optional concrete tree type; overrides the manifest rootType.")] string? rootType = null)
    {
        try
        {
            var imported = WorkflowArchive.Load(ResolveSource(sourceArchive), ResolveOptional(manifest));
            var effectiveRootType = rootType ?? imported.ManifestRootType;
            var importAssemblies = imported.Assemblies
                .Concat(assemblies ?? [])
                .Select(ResolveSource)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var assembly in importAssemblies)
                trust.Enforce(assembly);

            var request = new TaskImportRequest(
                ResolveSource(sourceArchive),
                importAssemblies,
                imported.Packages.Select(package => new TaskPackage(
                    package.Id, package.Version, package.TargetFramework, package.Sha256,
                    package.RequireSignature)).ToArray(),
                effectiveRootType,
                AllowExecution: false,
                AllowedCommands: [],
                SourceRoots: SourceRoots());

            return JsonSerializer.Serialize(new
            {
                status = "ok",
                task = TaskImporter.Import(store, taskId, request),
            }, Json);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    private IReadOnlyList<string> SourceRoots()
        => [store.Workspace, .. settings.ImportRoots];

    private string ResolveSource(string path)
    {
        var full = Path.GetFullPath(path);
        foreach (var root in SourceRoots())
        {
            if (TaskPaths.IsWithin(Path.GetFullPath(root), full)) return full;
        }

        throw new TaskPathException("Import source", full);
    }

    private string? ResolveOptional(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : ResolveSource(path);

    private static bool CanSee(CliPrincipal principal, TaskSummary task)
        => string.IsNullOrEmpty(task.Owner)
           || string.Equals(task.Owner, principal.Subject, StringComparison.Ordinal)
           || principal.HasScope(ToolScopes.Admin);

    private static string Error(string message)
        => JsonSerializer.Serialize(new { status = "error", message }, Json);
}

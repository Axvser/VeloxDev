using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

/// <summary>The terminal counterpart of the task management tools, for scripts and CI.</summary>
internal static class TaskCli
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static int Run(string[] args)
    {
        if (args.Length == 0) return Usage();
        if (args[0] is "--help" or "-h")
        {
            Console.WriteLine(UsageText);
            return 0;
        }

        var command = args[0];
        var options = Parse(args[1..]);
        if (options.Help) { Console.WriteLine(UsageText); return 0; }
        if (options.Workspace is null) return Fail("--workspace is required.");

        try
        {
            var store = new TaskStore(options.Workspace);
            return command switch
            {
                "list" => List(store, options),
                "create" => Create(store, options),
                "show" => Show(store, options),
                "import" => Import(store, options),
                "delete" => Delete(store, options),
                _ => Usage(),
            };
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>One-shot task execution for a terminal or CI.</summary>
    public static async Task<int> RunTaskAsync(string[] args, CancellationToken ct)
    {
        string? workspace = null, taskId = null, seed = null, dockerImage = null;
        int? start = null, timeoutMs = null;
        var nodeResult = false;
        var sandbox = SandboxKind.Auto;
        var memoryMb = 1024;
        var cpuPercent = 100;
        var maxProcesses = 64;
        var maxOpenFiles = 4096;
        var workerArgs = new List<string> { "--allow-execution" };

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--workspace": workspace = Next(args, ref i); break;
                case "--task": taskId = Next(args, ref i); break;
                case "--start": start = int.TryParse(Next(args, ref i), out var value) ? value : null; break;
                case "--node-result": nodeResult = true; break;
                case "--seed": seed = Next(args, ref i); break;
                case "--timeout-ms": timeoutMs = int.TryParse(Next(args, ref i), out var timeout) ? timeout : null; break;
                case "--sandbox":
                    sandbox = (Next(args, ref i) ?? "auto").ToLowerInvariant() switch
                    {
                        "native" => SandboxKind.Native,
                        "windows" => SandboxKind.WindowsJob,
                        "docker" => SandboxKind.Docker,
                        "best-effort" => SandboxKind.BestEffort,
                        _ => SandboxKind.Auto,
                    };
                    break;
                case "--docker-image": dockerImage = Next(args, ref i); break;
                case "--task-memory-mb": memoryMb = int.TryParse(Next(args, ref i), out var mem) ? mem : memoryMb; break;
                case "--task-cpu-percent": cpuPercent = int.TryParse(Next(args, ref i), out var cpu) ? cpu : cpuPercent; break;
                case "--task-max-processes": maxProcesses = int.TryParse(Next(args, ref i), out var procs) ? procs : maxProcesses; break;
                case "--task-max-open-files": maxOpenFiles = int.TryParse(Next(args, ref i), out var files) ? files : maxOpenFiles; break;
                case "--allow-command" or "--allow-tool" or "--deny-tool" or "--max-result-chars" or "--log-level" or "--log-format":
                    workerArgs.Add(args[i]);
                    if (i + 1 < args.Length) workerArgs.Add(args[++i]);
                    break;
                case "--read-only" or "--metrics": workerArgs.Add(args[i]); break;
                case "--help" or "-h":
                    Console.WriteLine(UsageText);
                    return 0;
            }
        }

        if (workspace is null || taskId is null || start is null)
        {
            Console.Error.WriteLine("run: --workspace, --task and --start are required.");
            return 2;
        }

        var settings = new TaskWorkerSettings(
            sandbox,
            dockerImage,
            new ResourceLimits(memoryMb, cpuPercent, maxProcesses, maxOpenFiles),
            1,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromMilliseconds(timeoutMs ?? 300_000),
            1,
            workerArgs);

        try
        {
            var store = new TaskStore(workspace);
            var task = TaskDirectory.Open(store.DirectoryFor(taskId));
            await using var client = await TaskWorkerClient.StartAsync(task, settings, ct).ConfigureAwait(false);
            var tool = nodeResult ? "GetNodeResult" : "RunCompiledWorkflow";
            var arguments = new AIFunctionArguments
            {
                [nodeResult ? "nodeIndex" : "startNodeIndex"] = start.Value,
            };
            if (seed is not null) arguments["seed"] = seed;
            if (timeoutMs is not null) arguments["timeoutMs"] = timeoutMs.Value;
            var result = await client.InvokeAsync(tool, arguments, ct).ConfigureAwait(false);
            Console.WriteLine(result);
            return IsOk(result) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"run: {ex.Message}");
            return 1;
        }
    }

    private static bool IsOk(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("status", out var status) &&
                   string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static int List(TaskStore store, Options options)
    {
        var scan = store.List();
        IEnumerable<TaskSummary> tasks = scan.Tasks;
        if (!string.IsNullOrWhiteSpace(options.Query))
        {
            tasks = tasks.Where(task =>
                task.Description.Contains(options.Query, StringComparison.OrdinalIgnoreCase));
        }

        var page = tasks.Take(options.Limit).ToArray();
        if (options.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                status = "ok",
                total = scan.Tasks.Count,
                tasks = page,
                warnings = scan.Warnings,
            }, Json));
            return 0;
        }

        foreach (var task in page)
            Console.WriteLine($"{task.Id}\t{task.CreatedAt:O}\t{task.Description}");
        foreach (var warning in scan.Warnings)
            Console.Error.WriteLine($"warning: {warning}");
        return 0;
    }

    private static int Create(TaskStore store, Options options)
    {
        if (string.IsNullOrWhiteSpace(options.Description))
            return Fail("--description is required.");

        WorkflowArchive? imported = null;
        var roots = SourceRoots(store, options);
        if (!string.IsNullOrWhiteSpace(options.SourceArchive))
            imported = WorkflowArchive.Load(Resolve(options.SourceArchive, roots), ResolveOptional(options.Manifest, roots));

        var rootType = options.RootType ?? imported?.ManifestRootType;
        var archiveJson = imported?.Json ?? new TreeDefaultViewModel().Serialize();
        var skeleton = JsonSerializer.Serialize(new
        {
            assemblies = Array.Empty<string>(),
            packages = Array.Empty<object>(),
            rootType,
            allowExecution = false,
            allowedCommands = Array.Empty<string>(),
        }, Json);

        var (metadata, created) = store.CreateOrGet(
            options.Description, options.RequestId, archiveJson, skeleton, rootType);
        if (!created)
        {
            Console.WriteLine(JsonSerializer.Serialize(metadata, Json));
            return 0;
        }

        var assemblies = (imported?.Assemblies ?? [])
            .Concat(options.Assemblies.Select(path => Resolve(path, roots)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var trust = PluginTrustPolicy.Create(options.PluginAllowlist, options.PluginSigners, store.Workspace);
        foreach (var assembly in assemblies) trust.Enforce(assembly);

        if (!string.IsNullOrWhiteSpace(options.SourceArchive) || assemblies.Length > 0)
        {
            metadata = TaskImporter.Import(store, metadata.Id, new TaskImportRequest(
                imported is not null ? Resolve(options.SourceArchive!, roots) : store.ArchivePath(metadata.Id),
                assemblies,
                imported?.Packages.Select(package => new TaskPackage(
                    package.Id, package.Version, package.TargetFramework, package.Sha256,
                    package.RequireSignature)).ToArray() ?? [],
                rootType,
                AllowExecution: false,
                AllowedCommands: [],
                SourceRoots: roots));
        }

        Console.WriteLine(JsonSerializer.Serialize(metadata, Json));
        return 0;
    }

    private static int Show(TaskStore store, Options options)
    {
        if (options.Id is null) return Fail("--id is required.");
        Console.WriteLine(JsonSerializer.Serialize(store.Read(options.Id), Json));
        return 0;
    }

    private static int Import(TaskStore store, Options options)
    {
        if (options.Id is null || string.IsNullOrWhiteSpace(options.SourceArchive))
            return Fail("--id and --source-archive are required.");

        var roots = SourceRoots(store, options);
        var imported = WorkflowArchive.Load(
            Resolve(options.SourceArchive, roots), ResolveOptional(options.Manifest, roots));
        var rootType = options.RootType ?? imported.ManifestRootType;
        var assemblies = imported.Assemblies
            .Concat(options.Assemblies.Select(path => Resolve(path, roots)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var trust = PluginTrustPolicy.Create(options.PluginAllowlist, options.PluginSigners, store.Workspace);
        foreach (var assembly in assemblies) trust.Enforce(assembly);

        var metadata = TaskImporter.Import(store, options.Id, new TaskImportRequest(
            Resolve(options.SourceArchive, roots),
            assemblies,
            imported.Packages.Select(package => new TaskPackage(
                package.Id, package.Version, package.TargetFramework, package.Sha256,
                package.RequireSignature)).ToArray(),
            rootType,
            AllowExecution: false,
            AllowedCommands: [],
            SourceRoots: roots));

        Console.WriteLine(JsonSerializer.Serialize(metadata, Json));
        return 0;
    }

    private static int Delete(TaskStore store, Options options)
    {
        if (options.Id is null) return Fail("--id is required.");
        store.Delete(options.Id, options.Permanent);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            status = "ok",
            taskId = TaskId.Normalize(options.Id),
            permanently = options.Permanent,
        }, Json));
        return 0;
    }

    private static IReadOnlyList<string> SourceRoots(TaskStore store, Options options)
        => [store.Workspace, .. options.ImportRoots];

    private static string Resolve(string path, IReadOnlyList<string> roots)
    {
        var full = Path.GetFullPath(path);
        foreach (var root in roots)
        {
            if (TaskPaths.IsWithin(Path.GetFullPath(root), full)) return full;
        }

        throw new TaskPathException("Import source", full);
    }

    private static string? ResolveOptional(string? path, IReadOnlyList<string> roots)
        => string.IsNullOrWhiteSpace(path) ? null : Resolve(path, roots);

    private static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--workspace": options.Workspace = Next(args, ref i); break;
                case "--description": options.Description = Next(args, ref i); break;
                case "--request-id": options.RequestId = Next(args, ref i); break;
                case "--source-archive": options.SourceArchive = Next(args, ref i); break;
                case "--manifest": options.Manifest = Next(args, ref i); break;
                case "--assembly": options.Assemblies.Add(Next(args, ref i) ?? ""); break;
                case "--root-type": options.RootType = Next(args, ref i); break;
                case "--id": options.Id = Next(args, ref i); break;
                case "--import-root": options.ImportRoots.Add(Path.GetFullPath(Next(args, ref i) ?? "")); break;
                case "--plugin-allowlist": options.PluginAllowlist = Next(args, ref i); break;
                case "--plugin-signer": options.PluginSigners.Add(Next(args, ref i) ?? ""); break;
                case "--query": options.Query = Next(args, ref i); break;
                case "--limit": options.Limit = int.TryParse(Next(args, ref i), out var limit) ? limit : 50; break;
                case "--permanent": options.Permanent = true; break;
                case "--json": options.Json = true; break;
                case "--help" or "-h": options.Help = true; break;
            }
        }

        options.Limit = Math.Clamp(options.Limit, 1, 200);
        return options;
    }

    private sealed class Options
    {
        public string? Workspace { get; set; }
        public string? Description { get; set; }
        public string? RequestId { get; set; }
        public string? SourceArchive { get; set; }
        public string? Manifest { get; set; }
        public List<string> Assemblies { get; } = [];
        public string? RootType { get; set; }
        public string? Id { get; set; }
        public List<string> ImportRoots { get; } = [];
        public string? PluginAllowlist { get; set; }
        public List<string> PluginSigners { get; } = [];
        public string? Query { get; set; }
        public int Limit { get; set; } = 50;
        public bool Permanent { get; set; }
        public bool Json { get; set; }
        public bool Help { get; set; }
    }

    private static string? Next(string[] args, ref int index)
        => ++index < args.Length ? args[index] : null;

    private static int Usage()
    {
        Console.Error.WriteLine(UsageText);
        return 2;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"task: {message}");
        return 1;
    }

    private const string UsageText = """
        veloxdev task <list|create|show|import|delete> --workspace <dir> [options]

          list    [--query text] [--limit n] [--json]
          create  --description text [--request-id id] [--source-archive path]
                  [--manifest path] [--assembly path]... [--root-type name]
                  [--import-root dir]... [--plugin-allowlist path] [--plugin-signer thumb]...
          show    --id <task-id>
          import  --id <task-id> --source-archive path [--manifest path]
                  [--assembly path]... [--root-type name] [--import-root dir]...
          delete  --id <task-id> [--permanent]
        """;
}

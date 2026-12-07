using System.Text.Json;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli;

/// <summary>Read-only preflight for a task workspace.</summary>
internal static class TaskDoctor
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static int Run(string[] args)
    {
        string? workspace = null;
        var json = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--workspace": workspace = ++i < args.Length ? args[i] : null; break;
                case "--json": json = true; break;
                case "--help" or "-h":
                    Console.WriteLine("veloxdev doctor --workspace <dir> [--json]");
                    return 0;
            }
        }

        if (string.IsNullOrWhiteSpace(workspace))
        {
            Console.Error.WriteLine("doctor: --workspace is required.");
            return 2;
        }

        var checks = new List<object>();
        var errors = 0;
        var warnings = 0;

        void Add(string name, string status, string message)
        {
            checks.Add(new { name, status, message });
            if (status == "error") errors++;
            if (status == "warn") warnings++;
        }

        try
        {
            var store = new TaskStore(workspace);
            var scan = store.List();
            Add("workspace", "ok", store.Workspace);
            Add("tasks", scan.Warnings.Count == 0 ? "ok" : "warn",
                $"{scan.Tasks.Count} task(s); {scan.Warnings.Count} warning(s)");
            foreach (var warning in scan.Warnings)
                checks.Add(new { name = "task-warning", status = "warn", message = warning });

            var probe = Path.Combine(store.TasksRoot, $".doctor-{Guid.NewGuid():N}.json");
            try
            {
                AtomicFile.WriteAllText(probe, "{}");
                File.Delete(probe);
                Add("atomic-write", "ok", "workspace supports same-directory replace");
            }
            catch (Exception ex)
            {
                Add("atomic-write", "error", ex.Message);
            }

            var lockPath = Path.Combine(store.TasksRoot, ".doctor.lock");
            try
            {
                using var taskLock = TaskLock.Acquire(lockPath, TimeSpan.FromSeconds(2));
                Add("file-lock", "ok", "exclusive lock acquired");
            }
            catch (Exception ex)
            {
                Add("file-lock", "error", ex.Message);
            }

            var kind = SandboxFactory.Detect();
            Add("sandbox", kind == SandboxKind.BestEffort ? "warn" : "ok", kind.ToString());
            Add("runtime", "ok", Environment.Version.ToString());
        }
        catch (Exception ex)
        {
            Add("workspace", "error", ex.Message);
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                status = errors == 0 ? "ok" : "error",
                errors,
                warnings,
                checks,
            }, IndentedJson));
        }
        else
        {
            foreach (var check in checks)
                Console.WriteLine(JsonSerializer.Serialize(check));
        }

        return errors == 0 ? 0 : 1;
    }
}

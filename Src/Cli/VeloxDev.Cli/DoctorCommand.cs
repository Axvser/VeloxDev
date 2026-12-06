using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace VeloxDev.Cli;

/// <summary>
/// The <c>doctor</c> command: a read-only preflight of the environment this archive will run in. It never loads
/// plugin code — assembly references are read from metadata, not by loading the assembly.
/// </summary>
internal static class DoctorCommand
{
    public static int Run(CliOptions options)
    {
        var report = new DoctorReport();

        try
        {
            ReportRuntime(report);
            ReportConfig(options, report);
            var archive = ReportArchive(options, report);
            ReportAssemblies(options, archive, report);
            ReportWorkspace(options, report);
            ReportPluginTrust(options, report);
            ReportHttp(options, report);
            ReportExecution(options, archive, report);
        }
        catch (Exception ex)
        {
            report.Error("unexpected", ex.Message);
        }

        report.Write(options.Json);
        return report.ErrorCount == 0 ? 0 : 1;
    }

    private static void ReportRuntime(DoctorReport report)
    {
        var cli = typeof(DoctorCommand).Assembly;
        var version = cli.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? cli.GetName().Version?.ToString()
            ?? "unknown";

        report.Ok("runtime",
            $"veloxdev {version}; {RuntimeInformation.FrameworkDescription} (CLR {Environment.Version}); " +
            $"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}.");
    }

    // 只报「哪些文件已加载」；配置文件的内容（可能含 token / 证书密码）不回显。
    private static void ReportConfig(CliOptions options, DoctorReport report)
    {
        if (options.ConfigFiles.Count == 0)
        {
            report.Info("config", "no startup config file was loaded.");
            return;
        }

        report.Ok("config",
            $"{options.ConfigFiles.Count} file(s), lowest precedence first: {string.Join(", ", options.ConfigFiles)}.");

        if (options.ProjectConfig.WasIgnored)
        {
            report.Warn("config-trust",
                $"ignored {string.Join(", ", options.ProjectConfig.IgnoredKeys)} from the untrusted project config " +
                $"{options.ProjectConfig.File}; pass --trust-project-config or set " +
                "VELOXDEV_TRUST_PROJECT_CONFIG=1 to allow them.");
        }
        else if (options.ProjectConfig.File is not null)
        {
            report.Info("config-trust", options.ProjectConfig.Trusted
                ? $"project config {options.ProjectConfig.File} is trusted."
                : $"project config {options.ProjectConfig.File} is untrusted but contained no dangerous keys.");
        }
    }

    private static WorkflowArchive? ReportArchive(CliOptions options, DoctorReport report)
    {
        if (string.IsNullOrWhiteSpace(options.Archive))
        {
            report.Warn("archive", "no --archive supplied; archive and dependency checks are limited.");
            if (options.Manifest is { } manifestOnly)
                ReportManifestOnly(manifestOnly, report);
            return null;
        }

        try
        {
            var archive = WorkflowArchive.Load(options.Archive, options.Manifest);
            report.Ok("archive",
                $"parsed {archive.Path} ({archive.Json.Length} chars, {archive.Assemblies.Count} manifest assemblies).");

            if (archive.ManifestPath is { } manifest)
                report.Ok("manifest", $"parsed {manifest} ({archive.Packages.Count} pinned packages).");
            else
                report.Info("manifest", "no sidecar manifest.");

            return archive;
        }
        catch (Exception ex)
        {
            report.Error("archive", ex.Message);
            return null;
        }
    }

    private static void ReportManifestOnly(string manifest, DoctorReport report)
    {
        if (!File.Exists(manifest))
        {
            report.Error("manifest", $"the manifest was not found: {Path.GetFullPath(manifest)}");
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            report.Ok("manifest", $"parsed {Path.GetFullPath(manifest)}.");
        }
        catch (Exception ex)
        {
            report.Error("manifest", $"the manifest is not valid JSON: {ex.Message}");
        }
    }

    private static void ReportAssemblies(CliOptions options, WorkflowArchive? archive, DoctorReport report)
    {
        var paths = new List<string>(options.Assemblies);
        if (archive is not null) paths.AddRange(archive.Assemblies);
        if (paths.Count == 0)
        {
            report.Info("assemblies", "no dependency assemblies were named.");
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            string full;
            try { full = Path.GetFullPath(path); }
            catch (Exception ex)
            {
                report.Error("assembly", $"'{path}' is not a valid path: {ex.Message}");
                continue;
            }

            if (!seen.Add(full)) continue;

            if (!File.Exists(full))
            {
                report.Error("assembly", $"the assembly was not found: {full}");
                continue;
            }

            try
            {
                var info = ReadMetadata(full);
                if (!info.IsManaged)
                {
                    report.Warn("assembly", $"{full} has no managed metadata.");
                    continue;
                }

                report.Ok("assembly", $"{info.Name} {info.Version} ({full}).");
                ReportDrift(full, info, report);
            }
            catch (Exception ex)
            {
                report.Error("assembly", $"{full} could not be read as a .NET assembly: {ex.Message}");
            }
        }
    }

    private static void ReportDrift(string path, MetadataInfo info, DoctorReport report)
    {
        foreach (var (reference, wanted) in info.References)
        {
            var loaded = HostVersion(reference);
            if (loaded is null) continue;

            if (wanted.Major != loaded.Major)
            {
                report.Warn("plugin-drift",
                    $"{info.Name} references {reference} {wanted} but the host loads {loaded} (major mismatch): {path}");
            }
            else if (wanted != loaded)
            {
                report.Warn("plugin-drift",
                    $"{info.Name} references {reference} {wanted} but the host loads {loaded}: {path}");
            }
        }
    }

    private static Version? HostVersion(string assemblyName) => assemblyName switch
    {
        "VeloxDev.Core" => typeof(VeloxDev.WorkflowSystem.ITreeComponent).Assembly.GetName().Version,
        "VeloxDev.Extensions.Agent" => typeof(VeloxDev.AI.Workflow.WorkflowAgentScope).Assembly.GetName().Version,
        "VeloxDev.Extensions.Execution" => AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(assembly => assembly.GetName().Name == assemblyName)?.GetName().Version,
        _ => null,
    };

    private static void ReportWorkspace(CliOptions options, DoctorReport report)
    {
        if (string.IsNullOrWhiteSpace(options.Workspace))
        {
            report.Info("workspace", "no --workspace sandbox requested.");
            return;
        }

        string workspace;
        try
        {
            workspace = WorkspaceRule.Normalize(options.Workspace)!;
        }
        catch (Exception ex)
        {
            report.Error("workspace", ex.Message);
            return;
        }

        var paths = new List<(string? Path, string What)>
        {
            (options.Archive, "Archive"),
            (options.Manifest, "Manifest"),
            (options.CheckpointFile, "Checkpoint file"),
            (options.LogFile, "Log file"),
            (options.AuditFile, "Audit file"),
            (options.PluginAllowlist, "Plugin allowlist"),
        };
        paths.AddRange(options.Assemblies.Select(path => ((string?)path, "Dependency assembly")));

        var outside = new List<string>();
        foreach (var (path, what) in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try { WorkspaceRule.Ensure(workspace, path, what); }
            catch (Exception ex) { outside.Add(ex.Message); }
        }

        if (outside.Count == 0)
            report.Ok("workspace", $"all named paths are inside {workspace}.");
        else
            report.Error("workspace", string.Join(" ", outside));
    }

    private static void ReportPluginTrust(CliOptions options, DoctorReport report)
    {
        if (options.PluginAllowlist is null && options.PluginSigners.Count == 0)
        {
            report.Info("plugin-trust",
                "no --plugin-allowlist or --plugin-signer; plugin files are loaded unverified.");
            return;
        }

        if (options.PluginSigners.Count > 0 && !OperatingSystem.IsWindows())
        {
            report.Error("plugin-trust",
                "--plugin-signer needs Windows Authenticode; use --plugin-allowlist on this platform.");
            return;
        }

        if (options.PluginAllowlist is not { } allowlist)
        {
            report.Ok("plugin-trust",
                $"signature-only policy with {options.PluginSigners.Count} signer thumbprint(s).");
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(allowlist);
        }
        catch (Exception ex)
        {
            report.Error("plugin-trust", $"'{allowlist}' is not a valid path: {ex.Message}");
            return;
        }

        if (!File.Exists(full))
        {
            report.Error("plugin-trust", $"the allowlist was not found: {full}");
            return;
        }

        try
        {
            // Parses the file only; no plugin code is read or executed here.
            var hashes = PluginTrustPolicy.ParseAllowlistFile(full);
            var signers = options.PluginSigners.Count > 0
                ? $" plus {options.PluginSigners.Count} signer thumbprint(s)"
                : string.Empty;
            report.Ok("plugin-trust", $"{hashes.Count} hash(es) in {full}{signers}.");
        }
        catch (Exception ex)
        {
            report.Error("plugin-trust", ex.Message);
        }
    }

    private static void ReportHttp(CliOptions options, DoctorReport report)
    {
        if (!options.Http)
        {
            report.Info("http", "HTTP transport not requested; no bearer token is required.");
            return;
        }

        if (string.IsNullOrWhiteSpace(options.HttpToken))
        {
            report.Error("http-token",
                "HTTP was requested but no token resolved from --http-token-file, VELOXDEV_MCP_TOKEN or --http-token.");
            return;
        }

        report.Ok("http-token", $"bearer token resolved from {options.HttpTokenSource}.");
        report.Info("http",
            $"would serve {(options.HttpUsesHttps ? "https" : "http")} on {options.HttpHost}:{options.HttpPort} " +
            $"(rate limit {options.HttpRateLimit}/min per IP, body cap {options.HttpMaxBodyBytes} bytes).");
    }

    private static void ReportExecution(CliOptions options, WorkflowArchive? archive, DoctorReport report)
    {
        var manifestAllows = archive?.ManifestAllowsExecution == true;
        var enabled = options.AllowExecution || manifestAllows;
        var mode = !enabled
            ? "disabled"
            : options.InProcessExecution ? "in-process (debug/controlled host)" : "isolated worker";

        report.Ok("execution",
            $"{mode}; --allow-execution={(options.AllowExecution ? "on" : "off")}, " +
            $"manifest allowExecution={(manifestAllows ? "on" : "off")}.");
    }

    private static MetadataInfo ReadMetadata(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) return new MetadataInfo(string.Empty, new Version(), false, []);

        var reader = pe.GetMetadataReader();
        var definition = reader.GetAssemblyDefinition();
        var name = reader.GetString(definition.Name);
        var references = new List<(string Name, Version Version)>();
        foreach (var handle in reader.AssemblyReferences)
        {
            var reference = reader.GetAssemblyReference(handle);
            references.Add((reader.GetString(reference.Name), reference.Version));
        }

        return new MetadataInfo(name, definition.Version, true, references);
    }

    private sealed record MetadataInfo(
        string Name, Version Version, bool IsManaged, IReadOnlyList<(string Name, Version Version)> References);
}

internal sealed class DoctorReport
{
    private readonly List<DoctorCheck> _checks = [];

    public int ErrorCount => _checks.Count(check => check.Status == "error");
    public int WarningCount => _checks.Count(check => check.Status == "warn");

    public void Ok(string name, string message) => Add(name, "ok", message);
    public void Warn(string name, string message) => Add(name, "warn", message);
    public void Error(string name, string message) => Add(name, "error", message);
    public void Info(string name, string message) => Add(name, "info", message);

    private void Add(string name, string status, string message) => _checks.Add(new DoctorCheck(name, status, message));

    public void Write(bool json)
    {
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new
            {
                status = ErrorCount > 0 ? "error" : WarningCount > 0 ? "warn" : "ok",
                errors = ErrorCount,
                warnings = WarningCount,
                checks = _checks.Select(check => new
                {
                    name = check.Name,
                    status = check.Status,
                    message = check.Message,
                }),
            }));
            return;
        }

        foreach (var check in _checks)
            Console.Out.WriteLine($"[{check.Status}] {check.Name}: {check.Message}");

        Console.Out.WriteLine(ErrorCount > 0
            ? $"doctor: {ErrorCount} error(s), {WarningCount} warning(s)"
            : WarningCount > 0
                ? $"doctor: ok ({WarningCount} warning(s))"
                : "doctor: ok");
    }

    private sealed record DoctorCheck(string Name, string Status, string Message);
}

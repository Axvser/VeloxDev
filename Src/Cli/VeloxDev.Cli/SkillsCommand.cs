using System.Globalization;
using System.Text.Json;

namespace VeloxDev.Cli;

/// <summary>Installs or updates the VeloxDev skills from GitHub without a repository checkout.</summary>
internal static class SkillsCommand
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        SkillsOptions options;
        try
        {
            options = SkillsOptions.Parse(args);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(SkillsOptions.Usage);
            return 2;
        }

        if (options.Help || options.Command is null)
        {
            Console.WriteLine(SkillsOptions.Usage);
            return 0;
        }

        try
        {
            // 内嵌安装不碰网络，因此只有显式指定 GitHub 来源时才建 HttpClient。
            using var handler = options.UsesGitHub ? new SocketsHttpHandler() : null;
            using var http = handler is null ? null : new HttpClient(handler);
            var client = http is null
                ? null
                : new GitHubSkillsClient(http, Environment.GetEnvironmentVariable("GITHUB_TOKEN"), options.Timeout);
            var installer = new SkillsInstaller(client, options);
            var result = await installer.RunAsync(cancellationToken).ConfigureAwait(false);

            if (options.Json) WriteJson(result);
            else WriteSummary(result);

            return options.Check && !result.UpToDate ? 1 : 0;
        }
        catch (SkillsException ex)
        {
            WriteError(options.Json, ex.Kind, ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            WriteError(options.Json, "io", ex.Message);
            return 2;
        }
    }

    private static void WriteSummary(SkillsResult result)
    {
        var files = result.Files;
        var mode = result.Check ? "check" : result.DryRun ? "dry run" : "apply";
        var source = result.Source;
        if (!string.IsNullOrWhiteSpace(result.Tree))
            source += $", sha {Short(result.Tree)}";
        if (!string.IsNullOrWhiteSpace(result.Commit))
            source += $", commit {Short(result.Commit)}";

        Console.WriteLine(
            $"VeloxDev skills: {result.Skills.Count} skill(s), {files.Written.Count + files.Unchanged.Count} file(s)");
        Console.WriteLine($"  repo       {result.Repo}@{result.Ref}");
        Console.WriteLine($"  source     {source}");
        Console.WriteLine($"  dest       {result.Destination}");
        Console.WriteLine($"  mode       {mode}");
        Console.WriteLine($"  written    {files.Written.Count}");
        Console.WriteLine($"  unchanged  {files.Unchanged.Count}");
        Console.WriteLine($"  removed    {files.Removed.Count}");
        if (files.Stale.Count > 0)
            Console.WriteLine($"  stale kept {files.Stale.Count} (--no-clean)");
        Console.WriteLine($"  manifest   {(result.ManifestChanged ? "changed" : "unchanged")}");
        Console.WriteLine("  skills     " + string.Join(", ", result.Skills));
        if (result.Check || result.DryRun)
            Console.WriteLine($"  status     {(result.UpToDate ? "up to date" : "changes pending")}");

        foreach (var warning in result.Warnings)
            Console.Error.WriteLine($"  warning    {warning}");
    }

    private static void WriteJson(SkillsResult result)
    {
        var payload = new
        {
            ok = true,
            repo = result.Repo,
            @ref = result.Ref,
            subdir = result.Subdir,
            source = result.Source,
            tree = result.Tree,
            commit = result.Commit,
            destination = result.Destination,
            dry_run = result.DryRun,
            check = result.Check,
            clean = result.Clean,
            skills = result.Skills,
            files = new
            {
                written = result.Files.Written,
                unchanged = result.Files.Unchanged,
                removed = result.Files.Removed,
                stale = result.Files.Stale,
            },
            counts = new
            {
                skills = result.Skills.Count,
                files = result.Files.Written.Count + result.Files.Unchanged.Count,
                written = result.Files.Written.Count,
                unchanged = result.Files.Unchanged.Count,
                removed = result.Files.Removed.Count,
                stale = result.Files.Stale.Count,
            },
            manifest = new
            {
                path = result.ManifestPath,
                changed = result.ManifestChanged,
            },
            up_to_date = result.UpToDate,
            warnings = result.Warnings,
        };

        Console.WriteLine(JsonSerializer.Serialize(payload, IndentedJson));
    }

    private static void WriteError(bool json, string kind, string message)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, kind, error = message }));
        }
        else
        {
            Console.Error.WriteLine($"error: {message}");
        }
    }

    private static string Short(string value)
        => value.Length <= 12 ? value : value[..12];
}

internal sealed class SkillsOptions
{
    public const string Usage = """
        VeloxDev.Cli — install or update the VeloxDev skills bundled with this CLI.

        Usage:
          veloxdev skills install --dest <dir> [options]
          veloxdev skills update  --dest <dir> [options]   (same as install)
          veloxdev skills check   --dest <dir> [options]   (no writes; exit 1 when changes are pending)

        Options:
          --dest <dir>         Skills root (default ~/.veloxdev/skills).
          --repo <owner/name>  Fetch from GitHub instead of the bundled skills (default Axvser/VeloxDev).
          --ref <ref>          Fetch a branch, tag or commit from GitHub instead of the bundled skills.
          --subdir <name>      Fetch a repository subdirectory from GitHub instead of the bundled skills (default skills).
          --dry-run            Fetch and compare without writing.
          --check              Fetch and compare without writing; exit 1 when changes are pending.
          --json               Print one JSON object.
          --clean              Remove stale files listed in the manifest (default).
          --no-clean           Keep stale files and leave them in the manifest.
          --timeout <seconds>  Per-request timeout (default 30).
          --help               Show this text.

        Set GITHUB_TOKEN to read a private repository or raise the GitHub API rate limit.
        """;

    public string? Command { get; private set; }
    public string Dest { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".veloxdev", "skills");
    public string Repo { get; private set; } = "Axvser/VeloxDev";
    public string? Ref { get; private set; }
    public string Subdir { get; private set; } = "skills";
    public bool DryRun { get; private set; }
    public bool Check { get; private set; }
    public bool Json { get; private set; }
    public bool Clean { get; private set; } = true;
    public bool Help { get; private set; }
    public double Timeout { get; private set; } = 30;

    // 显式给出仓库、分支或子目录才走 GitHub；否则读随 CLI 嵌入的 skills。
    public bool UsesGitHub { get; private set; }

    public static SkillsOptions Parse(string[] args)
    {
        var options = new SkillsOptions();
        var index = 0;
        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            var command = args[0].ToLowerInvariant();
            if (command is not ("install" or "update" or "check"))
                throw new CliUsageException($"Unknown skills command '{args[0]}'.");
            options.Command = command;
            options.Check = command == "check";
            index = 1;
        }

        for (; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--dest": options.Dest = Value(args, ref index); break;
                case "--repo":
                    options.Repo = Value(args, ref index);
                    options.UsesGitHub = true;
                    break;
                case "--ref":
                    options.Ref = Value(args, ref index);
                    if (options.Ref.Length == 0) throw new CliUsageException("--ref cannot be empty.");
                    options.UsesGitHub = true;
                    break;
                case "--subdir":
                    options.Subdir = Value(args, ref index);
                    options.UsesGitHub = true;
                    break;
                case "--dry-run": options.DryRun = true; break;
                case "--check": options.Check = true; break;
                case "--json": options.Json = true; break;
                case "--clean": options.Clean = true; break;
                case "--no-clean": options.Clean = false; break;
                case "--help" or "-h": options.Help = true; break;
                case "--timeout":
                    options.Timeout = double.TryParse(
                        Value(args, ref index), CultureInfo.InvariantCulture, out var timeout)
                        ? timeout
                        : throw new CliUsageException("--timeout requires a positive number of seconds.");
                    if (options.Timeout <= 0)
                        throw new CliUsageException("--timeout requires a positive number of seconds.");
                    break;
                default:
                    throw new CliUsageException($"Unknown skills option '{args[index]}'.");
            }
        }

        if (options.Command is null && !options.Help && args.Length > 0)
            options.Command = "install";
        return options;
    }

    private static string Value(string[] args, ref int index)
    {
        if (++index >= args.Length) throw new CliUsageException("The option requires a value.");
        return args[index];
    }
}

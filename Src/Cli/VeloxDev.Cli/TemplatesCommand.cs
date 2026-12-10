using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using NuGet.Versioning;

namespace VeloxDev.Cli;

/// <summary>Lists and maintains the seven VeloxDev item-template packs through <c>dotnet new</c>.</summary>
internal static class TemplatesCommand
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
        => RunAsync(args, new DotnetNewRunner(), httpClient: null, cancellationToken);

    internal static async Task<int> RunAsync(
        string[] args, IDotnetNewRunner runner, HttpClient? httpClient, CancellationToken cancellationToken)
    {
        TemplatesOptions options;
        try
        {
            options = TemplatesOptions.Parse(args);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(TemplatesOptions.Usage);
            return 2;
        }

        if (options.Help)
        {
            Console.WriteLine(TemplatesOptions.Usage);
            return 0;
        }

        try
        {
            using var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All };
            using var ownedHttp = httpClient is null
                ? new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(options.Timeout) }
                : null;
            var http = httpClient ?? ownedHttp!;
            var client = new NuGetPackageClient(http);
            var hive = new TemplateHive(options.Hive);
            var (statuses, warnings) = await LoadStatusesAsync(
                client, hive, runner, options, cancellationToken).ConfigureAwait(false);

            return options.Command switch
            {
                "list" => List(statuses, warnings, options, hive),
                "check" => Check(statuses, warnings, options, hive),
                "install" or "update" => await InstallOrUpdateAsync(
                    statuses, warnings, options, hive, runner, cancellationToken).ConfigureAwait(false),
                "uninstall" => await UninstallAsync(
                    statuses, warnings, options, hive, runner, cancellationToken).ConfigureAwait(false),
                _ => 2,
            };
        }
        catch (TemplatesException ex)
        {
            WriteError(options.Json, ex.Kind, ex.Message);
            return ex.Kind == "network" ? 3 : 2;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException)
        {
            WriteError(options.Json, "network", ex.Message);
            return 3;
        }
    }

    private static async Task<(List<TemplateStatus> Statuses, List<string> Warnings)> LoadStatusesAsync(
        NuGetPackageClient client,
        TemplateHive hive,
        IDotnetNewRunner runner,
        TemplatesOptions options,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var latest = new Dictionary<string, (string? Stable, string? Preview)>(StringComparer.OrdinalIgnoreCase);
        var gate = new SemaphoreSlim(4);
        var queries = TemplatePackages.All.Select(async package =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var set = await client.GetVersionsAsync(options.Source, package.PackageId, cancellationToken)
                    .ConfigureAwait(false);
                foreach (var warning in set.Warnings)
                    lock (warnings) warnings.Add($"{package.PackageId}: {warning}");
                var stable = set.Versions.FirstOrDefault(row => row.Listed != false && !row.IsPrerelease);
                var preview = set.Versions.FirstOrDefault(row => row.Listed != false && row.IsPrerelease);
                lock (latest) latest[package.PackageId] = (stable?.Raw, preview?.Raw);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException)
            {
                lock (warnings) warnings.Add($"{package.PackageId}: {ex.Message}");
                lock (latest) latest[package.PackageId] = (null, null);
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(queries).ConfigureAwait(false);

        var installed = hive.ScanInstalledPackages();
        var local = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<TemplateInstallEntry> entries = [];
        try
        {
            var listing = await hive.ReadEntriesAsync(runner, cancellationToken).ConfigureAwait(false);
            entries = listing.Entries;
            if (listing.Warning is not null) warnings.Add(listing.Warning);
        }
        catch (TemplatesException ex)
        {
            warnings.Add(ex.Message);
        }

        foreach (var entry in entries)
        {
            var package = TemplateHive.LocalPackageFor(entry);
            if (package is null || entry.UninstallArgument is null) continue;
            if (!local.TryGetValue(package.PackageId, out var mounts))
                local[package.PackageId] = mounts = [];
            mounts.Add(entry.UninstallArgument);
        }

        var statuses = new List<TemplateStatus>();
        foreach (var package in TemplatePackages.All)
        {
            var versions = latest.TryGetValue(package.PackageId, out var found)
                ? found
                : (Stable: (string?)null, Preview: (string?)null);
            installed.TryGetValue(package.PackageId, out var installedVersion);
            local.TryGetValue(package.PackageId, out var mounts);
            statuses.Add(new TemplateStatus(
                package,
                installedVersion,
                mounts is null ? [] : mounts.ToArray(),
                versions.Stable,
                versions.Preview));
        }

        return (statuses, warnings);
    }

    private static int List(
        IReadOnlyList<TemplateStatus> statuses,
        IReadOnlyList<string> warnings,
        TemplatesOptions options,
        TemplateHive hive)
    {
        if (options.Json)
        {
            WriteJson(new
            {
                status = "ok",
                hive = hive.HiveRoot,
                packages = statuses.Select(StatusJson),
                warnings,
            });
            return 0;
        }

        var color = UseColor(options);
        Console.WriteLine($"VeloxDev templates — {SourceName(options.Source)}");
        Console.WriteLine($"  Hive: {hive.HiveRoot}");
        Console.WriteLine();
        Console.WriteLine("  Install or pin:");
        Console.WriteLine("    dotnet new install <PackageId>::<version>");
        Console.WriteLine("  Remove:");
        Console.WriteLine("    dotnet new uninstall <PackageId>");
        Console.WriteLine("  Local folder mounts are removed before a NuGet install.");
        Console.WriteLine();
        Console.WriteLine("  Package                          Installed        Source          Latest    Status");

        foreach (var status in statuses)
        {
            var target = TargetVersion(status, options);
            var installed = status.Installed?.ToNormalizedString() ?? "—";
            var source = SourceText(status);
            var latest = target ?? "—";
            var state = StatusText(status, target);
            var line = $"  {status.Package.PackageId,-32} {installed,-16} {source,-15} {latest,-9} {state}";

            if (color)
            {
                Console.ForegroundColor = status.LocalMounts.Count > 0 || IsOutdated(status, target)
                    ? ConsoleColor.Yellow
                    : status.Installed is null ? ConsoleColor.DarkGray : ConsoleColor.Green;
            }
            Console.WriteLine(line);
            if (color) Console.ResetColor();
        }

        foreach (var warning in warnings)
            Console.Error.WriteLine($"  warning: {warning}");
        return 0;
    }

    private static int Check(
        IReadOnlyList<TemplateStatus> statuses,
        IReadOnlyList<string> warnings,
        TemplatesOptions options,
        TemplateHive hive)
    {
        var pending = statuses.Where(status =>
            status.LocalMounts.Count > 0 || IsOutdated(status, TargetVersion(status, options))).ToList();

        if (options.Json)
        {
            WriteJson(new
            {
                status = "ok",
                hive = hive.HiveRoot,
                pending = pending.Count > 0,
                packages = statuses.Select(StatusJson),
                warnings,
            });
            return pending.Count > 0 ? 1 : 0;
        }

        if (pending.Count == 0)
        {
            Console.WriteLine($"VeloxDev templates are up to date in {hive.HiveRoot}.");
            return 0;
        }

        foreach (var status in pending)
        {
            if (status.LocalMounts.Count > 0)
            {
                Console.WriteLine(
                    $"{status.Package.PackageId}: local mount {string.Join(", ", status.LocalMounts)}");
            }
            else
            {
                Console.WriteLine(
                    $"{status.Package.PackageId}: {status.Installed} -> {TargetVersion(status, options)}");
            }
        }

        foreach (var warning in warnings)
            Console.Error.WriteLine($"  warning: {warning}");
        return 1;
    }

    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance",
        Justification = "The runner is an injection seam for the command tests.")]
    private static async Task<int> InstallOrUpdateAsync(
        IReadOnlyList<TemplateStatus> statuses,
        IReadOnlyList<string> warnings,
        TemplatesOptions options,
        TemplateHive hive,
        IDotnetNewRunner runner,
        CancellationToken cancellationToken)
    {
        var selected = SelectPackages(statuses, options);
        if (selected.Count == 0)
        {
            WriteError(options.Json, "usage",
                "Nothing selected. Pass --all or --platform <p>; update can also target installed packs.");
            return 2;
        }

        var plan = new List<TemplateAction>();
        foreach (var status in selected)
        {
            var target = TargetVersion(status, options);
            if (target is null)
            {
                WriteError(options.Json, "network",
                    $"No published version found for {status.Package.PackageId}.");
                return 3;
            }

            foreach (var mount in status.LocalMounts)
                plan.Add(new TemplateAction("cleanup", status.Package, mount, DotnetArgs(options, "uninstall", mount)));

            if (options.Version is null && status.Installed is not null && target is not null &&
                NuGetVersion.TryParse(status.Installed.ToNormalizedString(), out var installedVersion) &&
                NuGetVersion.TryParse(target, out var targetVersion) &&
                VersionComparer.VersionRelease.Compare(installedVersion, targetVersion) > 0)
            {
                plan.Add(new TemplateAction("skip", status.Package, target, []));
                continue;
            }

            if (status.Installed is not null && status.LocalMounts.Count == 0 &&
                string.Equals(status.Installed.ToNormalizedString(), target, StringComparison.OrdinalIgnoreCase))
            {
                plan.Add(new TemplateAction("skip", status.Package, target, []));
                continue;
            }

            var install = new List<string> { "install", $"{status.Package.PackageId}::{target}", "--force" };
            if (options.SourceExplicit)
            {
                install.Add("--nuget-source");
                install.Add(options.Source);
            }
            plan.Add(new TemplateAction("install", status.Package, target, DotnetArgs(options, install)));
        }

        if (options.DryRun)
        {
            if (options.Json)
            {
                WriteJson(new
                {
                    status = "ok",
                    hive = hive.HiveRoot,
                    dryRun = true,
                    actions = plan.Select(ActionJson),
                    warnings,
                });
            }
            else
            {
                PrintPlan(plan);
            }
            return 0;
        }

        var results = new List<object>();
        foreach (var action in plan.Where(action => action.Kind != "skip"))
        {
            var result = await runner.RunAsync(action.Arguments, cancellationToken).ConfigureAwait(false);
            results.Add(new { action = action.Kind, package = action.Package.PackageId, exitCode = result.ExitCode });
            if (!result.Succeeded)
            {
                if (options.Json)
                    WriteError(true, "dotnet", $"dotnet new failed for {action.Package.PackageId} ({action.Kind}).");
                WriteDotnetFailure(action, result);
                return 2;
            }
        }

        if (options.Json)
        {
            WriteJson(new
            {
                status = "ok",
                hive = hive.HiveRoot,
                dryRun = false,
                actions = plan.Select(ActionJson),
                results,
                warnings,
            });
        }
        else
        {
            Console.WriteLine("Template install complete.");
        }
        return 0;
    }

    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance",
        Justification = "The runner is an injection seam for the command tests.")]
    private static async Task<int> UninstallAsync(
        IReadOnlyList<TemplateStatus> statuses,
        IReadOnlyList<string> warnings,
        TemplatesOptions options,
        TemplateHive hive,
        IDotnetNewRunner runner,
        CancellationToken cancellationToken)
    {
        var selected = SelectPackages(statuses, options);
        if (selected.Count == 0)
        {
            WriteError(options.Json, "usage", "Nothing selected. Pass --all or --platform <p>.");
            return 2;
        }

        var plan = new List<TemplateAction>();
        foreach (var status in selected)
        {
            foreach (var mount in status.LocalMounts)
                plan.Add(new TemplateAction("cleanup", status.Package, mount, DotnetArgs(options, "uninstall", mount)));
            if (status.Installed is not null)
                plan.Add(new TemplateAction("uninstall", status.Package,
                    status.Installed.ToNormalizedString(), DotnetArgs(options, "uninstall", status.Package.PackageId)));
            if (status.LocalMounts.Count == 0 && status.Installed is null)
                plan.Add(new TemplateAction("skip", status.Package, null, []));
        }

        if (options.DryRun)
        {
            if (options.Json)
            {
                WriteJson(new
                {
                    status = "ok",
                    hive = hive.HiveRoot,
                    dryRun = true,
                    actions = plan.Select(ActionJson),
                    warnings,
                });
            }
            else
            {
                PrintPlan(plan);
            }
            return 0;
        }

        var results = new List<object>();
        foreach (var action in plan.Where(action => action.Kind != "skip"))
        {
            var result = await runner.RunAsync(action.Arguments, cancellationToken).ConfigureAwait(false);
            results.Add(new { action = action.Kind, package = action.Package.PackageId, exitCode = result.ExitCode });
            if (!result.Succeeded)
            {
                if (options.Json)
                    WriteError(true, "dotnet", $"dotnet new failed for {action.Package.PackageId} ({action.Kind}).");
                WriteDotnetFailure(action, result);
                return 2;
            }
        }

        if (options.Json)
        {
            WriteJson(new
            {
                status = "ok",
                hive = hive.HiveRoot,
                dryRun = false,
                actions = plan.Select(ActionJson),
                results,
                warnings,
            });
        }
        else
        {
            Console.WriteLine("Template uninstall complete.");
        }
        return 0;
    }

    private static IReadOnlyList<TemplateStatus> SelectPackages(
        IReadOnlyList<TemplateStatus> statuses, TemplatesOptions options)
    {
        if (options.All) return statuses;
        if (options.Platforms.Count > 0)
        {
            var wanted = options.Platforms.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return statuses.Where(status => wanted.Contains(status.Package.Platform)).ToList();
        }

        if (options.Command == "update" || options.Command == "uninstall")
            return statuses.Where(status => status.Installed is not null || status.LocalMounts.Count > 0).ToList();
        return [];
    }

    private static string? TargetVersion(TemplateStatus status, TemplatesOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Version)) return options.Version;
        return options.Prerelease
            ? status.LatestPrerelease ?? status.LatestStable
            : status.LatestStable;
    }

    private static bool IsOutdated(TemplateStatus status, string? target)
    {
        if (status.Installed is null || target is null) return false;
        return NuGetVersion.TryParse(status.Installed.ToNormalizedString(), out var installed) &&
            NuGetVersion.TryParse(target, out var wanted) &&
            VersionComparer.VersionRelease.Compare(installed, wanted) < 0;
    }

    private static string SourceText(TemplateStatus status)
    {
        if (status.LocalMounts.Count > 0 && status.Installed is not null) return "nuget+local";
        if (status.LocalMounts.Count > 0) return "local";
        return status.Installed is not null ? "nuget" : "—";
    }

    private static string StatusText(TemplateStatus status, string? target)
    {
        if (status.LocalMounts.Count > 0) return "local mount";
        if (status.Installed is null) return "not installed";
        if (target is null) return "latest unknown";
        return string.Equals(status.Installed.ToNormalizedString(), target, StringComparison.OrdinalIgnoreCase)
            ? "up to date"
            : IsOutdated(status, target) ? "update available" : "newer than latest";
    }

    private static List<string> DotnetArgs(TemplatesOptions options, params string[] arguments)
        => DotnetArgs(options, (IReadOnlyList<string>)arguments);

    private static List<string> DotnetArgs(TemplatesOptions options, IReadOnlyList<string> arguments)
    {
        var list = new List<string> { "new" };
        list.AddRange(arguments);
        if (!string.IsNullOrWhiteSpace(options.Hive))
        {
            list.Add("--debug:custom-hive");
            list.Add(options.Hive);
        }
        return list;
    }

    private static void PrintPlan(IReadOnlyList<TemplateAction> plan)
    {
        foreach (var action in plan)
        {
            if (action.Kind == "skip")
            {
                Console.WriteLine($"  {action.Package.PackageId}: already {action.Version}");
                continue;
            }

            Console.WriteLine($"  {action.Package.PackageId}: {action.Kind} {action.Version}");
            Console.WriteLine($"    dotnet {string.Join(' ', action.Arguments.Select(Quote))}");
        }
    }

    private static string Quote(string value)
        => value.Contains(' ') ? $"\"{value}\"" : value;

    private static void WriteDotnetFailure(TemplateAction action, DotnetNewResult result)
    {
        Console.Error.WriteLine(
            $"dotnet new failed for {action.Package.PackageId} ({action.Kind}) with exit code {result.ExitCode}.");
        var detail = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput.Trim()
            : result.StandardError.Trim();
        if (!string.IsNullOrWhiteSpace(detail)) Console.Error.WriteLine(detail);
    }

    private static bool UseColor(TemplatesOptions options)
        => !options.Json &&
            !Console.IsOutputRedirected &&
            Environment.GetEnvironmentVariable("NO_COLOR") is null &&
            !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);

    private static object StatusJson(TemplateStatus status) => new
    {
        package = status.Package.PackageId,
        platform = status.Package.Platform,
        installed = status.Installed?.ToNormalizedString(),
        localMounts = status.LocalMounts,
        latestStable = status.LatestStable,
        latestPreview = status.LatestPrerelease,
        status = StatusText(status, status.LatestStable),
    };

    private static object ActionJson(TemplateAction action) => new
    {
        action = action.Kind,
        package = action.Package.PackageId,
        version = action.Version,
        command = action.Arguments.Count == 0 ? null : "dotnet " + string.Join(' ', action.Arguments.Select(Quote)),
    };

    private static void WriteJson(object payload)
        => Console.WriteLine(JsonSerializer.Serialize(payload, IndentedJson));

    private static void WriteError(bool json, string kind, string message)
    {
        if (json) Console.WriteLine(JsonSerializer.Serialize(new { ok = false, kind, error = message }));
        else Console.Error.WriteLine($"error: {message}");
    }

    private static string SourceName(string source)
        => Uri.TryCreate(source, UriKind.Absolute, out var uri) ? uri.Host : source;
}

internal sealed record TemplateStatus(
    TemplatePackage Package,
    NuGetVersion? Installed,
    IReadOnlyList<string> LocalMounts,
    string? LatestStable,
    string? LatestPrerelease);

internal sealed record TemplateAction(
    string Kind,
    TemplatePackage Package,
    string? Version,
    IReadOnlyList<string> Arguments);

internal sealed class TemplatesOptions
{
    public const string Usage = """
        VeloxDev.Cli — manage the seven VeloxDev item-template packs through NuGet.

        Usage:
          veloxdev templates [list] [--json] [--prerelease] [--hive <dir>]
          veloxdev templates check [--json] [--prerelease] [--hive <dir>]
          veloxdev templates install --all | --platform <p>...
                                  [--version <v>] [--prerelease]
                                  [--source <url>] [--hive <dir>] [--dry-run] [--json]
          veloxdev templates update  [--all] [--platform <p>...]
                                  [--version <v>] [--prerelease]
                                  [--source <url>] [--hive <dir>] [--dry-run] [--json]
          veloxdev templates uninstall --all | --platform <p>...
                                  [--hive <dir>] [--dry-run] [--json]

        Platforms:
          wpf, avalonia, winui, maui, winforms, razor, jalium

        Options:
          --all                Select all seven packs.
          --platform <p>       Repeatable or comma-separated.
          --version <v>        Install this version instead of the latest.
          --prerelease         Include prerelease template packages.
          --source <url>       NuGet V3 service index (default https://api.nuget.org/v3/index.json).
          --hive <dir>         Template engine hive; maps to --debug:custom-hive. Default ~/.templateengine.
          --dry-run            Print the dotnet new commands without running them.
          --json               Print one JSON object.
          --timeout <seconds>  Per-request timeout (default 15).
          --help               Show this text.

        A local folder mount of the same pack is uninstalled before the NuGet install.
        The template engine owns the install: this command only runs `dotnet new install` / `uninstall`.
        """;

    public string Command { get; private set; } = "list";
    public List<string> Platforms { get; } = [];
    public bool All { get; private set; }
    public string? Version { get; private set; }
    public bool Prerelease { get; private set; }
    public string Source { get; private set; } = UpdateCommand.DefaultSource;
    public bool SourceExplicit { get; private set; }
    public string? Hive { get; private set; }
    public bool DryRun { get; private set; }
    public bool Json { get; private set; }
    public bool Help { get; private set; }
    public double Timeout { get; private set; } = 15;

    public static TemplatesOptions Parse(string[] args)
    {
        var options = new TemplatesOptions();
        var index = 0;
        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            var command = args[0].ToLowerInvariant();
            if (command is not ("list" or "check" or "install" or "update" or "uninstall"))
                throw new CliUsageException($"Unknown templates command '{args[0]}'.");
            options.Command = command;
            index = 1;
        }

        for (; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--all": options.All = true; break;
                case "--platform":
                    foreach (var platform in Value(args, ref index).Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var normalized = platform.Trim().ToLowerInvariant();
                        if (TemplatePackages.FindPlatform(normalized) is null)
                            throw new CliUsageException($"Unknown platform '{platform.Trim()}'.");
                        if (!options.Platforms.Any(platform =>
                                string.Equals(platform, normalized, StringComparison.OrdinalIgnoreCase)))
                            options.Platforms.Add(normalized);
                    }
                    break;
                case "--version":
                    options.Version = Value(args, ref index);
                    if (!NuGetVersion.TryParse(options.Version, out _))
                        throw new CliUsageException("--version requires a valid NuGet version.");
                    break;
                case "--prerelease": options.Prerelease = true; break;
                case "--source":
                    options.Source = Value(args, ref index);
                    options.SourceExplicit = true;
                    break;
                case "--hive": options.Hive = Value(args, ref index); break;
                case "--dry-run": options.DryRun = true; break;
                case "--json": options.Json = true; break;
                case "--check": options.Command = "check"; break;
                case "--timeout":
                    options.Timeout = double.TryParse(
                        Value(args, ref index), CultureInfo.InvariantCulture, out var timeout)
                        ? timeout
                        : throw new CliUsageException("--timeout requires a positive number of seconds.");
                    if (options.Timeout <= 0)
                        throw new CliUsageException("--timeout requires a positive number of seconds.");
                    break;
                case "--help" or "-h": options.Help = true; break;
                default:
                    throw new CliUsageException($"Unknown templates option '{args[index]}'.");
            }
        }

        return options;
    }

    private static string Value(string[] args, ref int index)
    {
        if (++index >= args.Length) throw new CliUsageException("The option requires a value.");
        return args[index];
    }
}

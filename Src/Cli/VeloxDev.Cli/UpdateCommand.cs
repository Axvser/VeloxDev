using System.Globalization;
using System.Net;
using System.Text.Json;
using NuGet.Versioning;

namespace VeloxDev.Cli;

/// <summary>Lists published <c>VeloxDev.Cli</c> versions and checks whether this process is current.</summary>
internal static class UpdateCommand
{
    internal const string PackageId = "VeloxDev.Cli";
    internal const string PackagePath = "veloxdev.cli";
    internal const string DefaultSource = "https://api.nuget.org/v3/index.json";
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        UpdateOptions options;
        try
        {
            options = UpdateOptions.Parse(args);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(UpdateOptions.Usage);
            return 2;
        }

        if (options.Help)
        {
            Console.WriteLine(UpdateOptions.Usage);
            return 0;
        }

        try
        {
            using var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(options.Timeout) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("veloxdev-update/1");
            var listing = await LoadAsync(http, options, cancellationToken).ConfigureAwait(false);

            if (options.Json) WriteJson(listing);
            else if (options.List) WriteTable(listing, options);
            else WriteCheck(listing, options);

            return options.Check && !listing.UpToDate ? 1 : 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
        {
            Console.Error.WriteLine($"update: {ex.Message}");
            return 3;
        }
    }

    // 从 NuGet V3 service index 取 flat container 与 registration 两个资源。
    internal static async Task<UpdateListing> LoadAsync(
        HttpClient http,
        UpdateOptions options,
        CancellationToken cancellationToken)
    {
        var client = new NuGetPackageClient(http);
        var set = await client.GetVersionsAsync(options.Source, PackageId, cancellationToken)
            .ConfigureAwait(false);
        var warnings = new List<string>(set.Warnings);

        var current = CliVersion.Numeric;
        var installed = NuGetVersion.TryParse(current, out var installedVersion) ? installedVersion : null;

        var rows = set.Versions.Select(item => new UpdateVersion(
            item.Raw,
            item.IsPrerelease,
            item.Listed,
            item.Published,
            installedVersion is not null && VersionComparer.VersionRelease.Equals(item.Version, installedVersion),
            LatestStable: false,
            LatestPrerelease: false)).ToList();

        var latestStable = rows.FirstOrDefault(row => !row.IsPrerelease && row.Listed != false);
        var latestPrerelease = rows.FirstOrDefault(row => row.IsPrerelease && row.Listed != false);
        if (latestStable is not null)
        {
            var index = rows.IndexOf(latestStable);
            rows[index] = latestStable with { LatestStable = true };
        }
        if (latestPrerelease is not null)
        {
            var index = rows.IndexOf(latestPrerelease);
            rows[index] = latestPrerelease with { LatestPrerelease = true };
        }

        var target = options.IncludePrerelease && latestPrerelease is not null ? latestPrerelease : latestStable;
        var upToDate = installedVersion is not null && target is not null &&
            VersionComparer.VersionRelease.Compare(installedVersion, NuGetVersion.Parse(target.Version)) >= 0;

        var visible = rows
            .Where(row => options.IncludePrerelease || !row.IsPrerelease || row.Installed)
            .ToList();
        if (options.Limit > 0 && visible.Count > options.Limit)
        {
            // 截断后仍保留当前版本与 latest，否则用户看不到自己装的是哪一版。
            var keep = visible.Take(options.Limit).ToHashSet();
            foreach (var pinned in visible.Where(row => row.Installed || row.Latest))
                keep.Add(pinned);
            visible = visible.Where(keep.Contains).ToList();
        }

        return new UpdateListing(
            options.Source,
            current,
            latestStable?.Version,
            latestPrerelease?.Version,
            upToDate,
            visible,
            warnings);
    }

    private static void WriteCheck(UpdateListing listing, UpdateOptions options)
    {
        var latest = options.IncludePrerelease ? listing.LatestPrerelease ?? listing.LatestStable : listing.LatestStable;
        var channel = options.IncludePrerelease ? "preview" : "stable";
        if (listing.UpToDate)
        {
            var current = NuGetVersion.TryParse(listing.Current, out var parsed) ? parsed : null;
            var target = latest is not null && NuGetVersion.TryParse(latest, out var latestVersion) ? latestVersion : null;
            if (current is not null && target is not null &&
                VersionComparer.VersionRelease.Compare(current, target) > 0)
            {
                Console.WriteLine($"{PackageId} {listing.Current} is newer than the latest published {channel} {latest}.");
            }
            else
            {
                Console.WriteLine($"{PackageId} {listing.Current} is up to date (latest {channel} {latest ?? "unknown"}).");
            }
            return;
        }

        Console.WriteLine($"{PackageId} {listing.Current} -> {latest} available.");
        Console.WriteLine("  dotnet tool update --global VeloxDev.Cli");
    }

    private static void WriteTable(UpdateListing listing, UpdateOptions options)
    {
        var color = !Console.IsOutputRedirected &&
            Environment.GetEnvironmentVariable("NO_COLOR") is null &&
            !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);

        Console.WriteLine($"{PackageId} — versions on {SourceName(listing.Source)}");
        Console.WriteLine();
        Console.WriteLine("  Install or switch to a specific version:");
        Console.WriteLine("    dotnet tool update  --global VeloxDev.Cli --version <version>");
        Console.WriteLine("    dotnet tool update  --global VeloxDev.Cli --version <version> --allow-downgrade");
        Console.WriteLine("    dotnet tool install --global VeloxDev.Cli --version <version>");
        Console.WriteLine();
        Console.WriteLine("  Latest stable:   dotnet tool update --global VeloxDev.Cli");
        Console.WriteLine("  Latest preview:  dotnet tool update --global VeloxDev.Cli --prerelease");
        Console.WriteLine();
        var currentPublished = listing.Versions.Any(row => row.Installed);
        var currentLabel = currentPublished ? listing.Current : $"{listing.Current} (not published on this source)";
        Console.WriteLine($"  Current: {currentLabel}   Latest stable: {listing.LatestStable ?? "—"}   Latest preview: {listing.LatestPrerelease ?? "—"}");
        Console.WriteLine();
        Console.WriteLine("  Version      Channel   Published   Status");

        foreach (var row in listing.Versions)
        {
            var status = string.Join(", ", new[]
            {
                row.Latest ? "latest" : null,
                row.Installed ? "installed" : null,
                row.Listed == false ? "unlisted" : null,
            }.Where(value => value is not null));

            var line = $"  {row.Version,-12} {(row.IsPrerelease ? "preview" : "stable"),-9} " +
                $"{(row.Published?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—"),-11} {status}";

            if (color)
            {
                Console.ForegroundColor = row.Latest ? ConsoleColor.Cyan
                    : row.Installed ? ConsoleColor.Green
                    : row.Listed == false ? ConsoleColor.DarkGray
                    : row.IsPrerelease ? ConsoleColor.Yellow
                    : Console.ForegroundColor;
            }
            Console.WriteLine(line);
            if (color) Console.ResetColor();
        }

        foreach (var warning in listing.Warnings)
            Console.Error.WriteLine($"  warning: {warning}");
    }

    private static void WriteJson(UpdateListing listing)
    {
        var payload = new
        {
            status = "ok",
            package = PackageId,
            source = listing.Source,
            current = listing.Current,
            latestStable = listing.LatestStable,
            latestPrerelease = listing.LatestPrerelease,
            upToDate = listing.UpToDate,
            versions = listing.Versions.Select(row => new
            {
                version = row.Version,
                channel = row.IsPrerelease ? "preview" : "stable",
                listed = row.Listed,
                published = row.Published?.ToString("O"),
                installed = row.Installed,
                latest = row.Latest,
            }),
            warnings = listing.Warnings,
        };

        Console.WriteLine(JsonSerializer.Serialize(payload, IndentedJson));
    }

    private static string SourceName(string source)
    {
        return Uri.TryCreate(source, UriKind.Absolute, out var uri) ? uri.Host : source;
    }
}

internal sealed record UpdateVersion(
    string Version,
    bool IsPrerelease,
    bool? Listed,
    DateTimeOffset? Published,
    bool Installed,
    bool LatestStable,
    bool LatestPrerelease)
{
    public bool Latest => LatestStable || LatestPrerelease;
}

internal sealed record UpdateListing(
    string Source,
    string Current,
    string? LatestStable,
    string? LatestPrerelease,
    bool UpToDate,
    IReadOnlyList<UpdateVersion> Versions,
    IReadOnlyList<string> Warnings);

internal sealed class UpdateOptions
{
    public const string Usage = """
        VeloxDev.Cli — version listing and update check.

        Usage:
          veloxdev update [--check] [--json] [--prerelease]
          veloxdev update --list [--json] [--prerelease] [--limit <n>]
                          [--source <v3 index URL>] [--timeout <seconds>]

        Options:
          --check          Compare the installed version with the latest; exit 1 when an update is available.
          --list           Print every published version with channel, publish date and status.
          --json           Print one JSON object instead of the table.
          --prerelease     Include prerelease versions and compare against the latest preview.
          --limit <n>      Show at most n rows; the installed and latest rows are always kept.
          --source <url>   NuGet V3 service index (default https://api.nuget.org/v3/index.json).
          --timeout <s>    Per-request timeout in seconds (default 10).
          --help           Show this text.

        Install a specific version:
          dotnet tool update  --global VeloxDev.Cli --version <version>
          dotnet tool update  --global VeloxDev.Cli --version <version> --allow-downgrade
          dotnet tool install --global VeloxDev.Cli --version <version>
        """;

    public bool Check { get; private set; }
    public bool List { get; private set; }
    public bool Json { get; private set; }
    public bool IncludePrerelease { get; private set; }
    public bool Help { get; private set; }
    public string Source { get; private set; } = UpdateCommand.DefaultSource;
    public double Timeout { get; private set; } = 10;
    public int Limit { get; private set; }

    public static UpdateOptions Parse(string[] args)
    {
        var options = new UpdateOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--check": options.Check = true; break;
                case "--list": options.List = true; break;
                case "--json": options.Json = true; break;
                case "--prerelease": options.IncludePrerelease = true; break;
                case "--help" or "-h": options.Help = true; break;
                case "--source":
                    options.Source = Value(args, ref i);
                    break;
                case "--timeout":
                    options.Timeout = double.TryParse(Value(args, ref i), CultureInfo.InvariantCulture, out var timeout)
                        ? timeout
                        : throw new CliUsageException("--timeout requires a positive number of seconds");
                    if (options.Timeout <= 0) throw new CliUsageException("--timeout requires a positive number of seconds");
                    break;
                case "--limit":
                    options.Limit = int.TryParse(Value(args, ref i), CultureInfo.InvariantCulture, out var limit)
                        ? limit
                        : throw new CliUsageException("--limit requires a non-negative integer");
                    if (options.Limit < 0) throw new CliUsageException("--limit requires a non-negative integer");
                    break;
                default:
                    throw new CliUsageException($"Unknown update option '{args[i]}'.");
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

using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;

namespace VeloxDev.Cli;

/// <summary>
/// Opt-in NuGet acquisition for manifest-declared plugin packages. This is deliberately never implicit:
/// package restore downloads and later executes third-party code.
/// </summary>
internal static class NuGetDependencyRestorer
{
    private static readonly HashSet<string> HostPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "VeloxDev.Core",
        "VeloxDev.Cli",
        "VeloxDev.Extensions.Agent",
        "VeloxDev.Extensions.Execution",
        "VeloxDev.Extensions.Telemetry",
        "VeloxDev.Extensions.DependencyInjection",
    };

    public static IReadOnlyList<string> Restore(
        IReadOnlyList<ArchivePackage> packages,
        string cacheRoot,
        IReadOnlyList<string> sources,
        TimeSpan timeout,
        bool verifySignatures,
        CancellationToken ct)
    {
        if (packages.Count == 0) return [];

        var missing = packages.Where(p => !HostPackages.Contains(p.Id)).ToArray();
        if (missing.Length == 0) return [];

        var work = Path.Combine(cacheRoot, "restore-" + Guid.NewGuid().ToString("N"));
        var packageRoot = Path.Combine(cacheRoot, "packages");
        var output = Path.Combine(work, "assemblies");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(packageRoot);
        Directory.CreateDirectory(output);

        var project = Path.Combine(work, "restore.csproj");
        File.WriteAllText(project, BuildProjectXml(missing, packageRoot, sources));

        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = work,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("restore");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("--verbosity");
        start.ArgumentList.Add("quiet");

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("dotnet restore could not be started.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);

        if (!process.WaitForExit((int)Math.Clamp(timeout.TotalMilliseconds, 1_000, 600_000)))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new InvalidOperationException(
                $"dotnet restore did not finish within {timeout.TotalSeconds:0} seconds for {Describe(missing)}.");
        }

        var error = stderr.GetAwaiter().GetResult().Trim();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"dotnet restore failed for {Describe(missing)}. " +
                "Check the package ids/versions, the configured sources and the local NuGet cache. " +
                "No assembly was loaded. " + Tail(error, 2_000));
        }

        var assetsPath = Path.Combine(work, "obj", "project.assets.json");
        if (!File.Exists(assetsPath))
            throw new InvalidOperationException($"dotnet restore produced no assets file: {assetsPath}");

        var assembled = ParseAndCopy(assetsPath, packageRoot, output, missing, verifySignatures);
        if (assembled.Count == 0)
            throw new InvalidOperationException(
                $"dotnet restore completed but no loadable assemblies were found for {Describe(missing)}. " +
                "The package may only contain analyzers, build assets or unsupported target frameworks.");

        return assembled;
    }

    internal static string BuildProjectXml(
        IReadOnlyList<ArchivePackage> packages,
        string packageRoot,
        IReadOnlyList<string> sources)
    {
        var builder = new StringBuilder();
        builder.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        builder.AppendLine("  <PropertyGroup>");
        builder.AppendLine("    <TargetFramework>net10.0</TargetFramework>");
        builder.AppendLine(CultureInfo.InvariantCulture, $"    <RestorePackagesPath>{Escape(packageRoot)}</RestorePackagesPath>");
        builder.AppendLine("    <NuGetAudit>false</NuGetAudit>");
        builder.AppendLine("    <DisableImplicitNuGetFallbackFolder>true</DisableImplicitNuGetFallbackFolder>");
        if (sources.Count > 0)
        {
            builder.AppendLine("    <RestoreSources>");
            foreach (var source in sources)
                builder.AppendLine(CultureInfo.InvariantCulture, $"      {Escape(source)}");
            builder.AppendLine("    </RestoreSources>");
        }
        builder.AppendLine("  </PropertyGroup>");
        builder.AppendLine("  <ItemGroup>");
        foreach (var package in packages)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"    <PackageReference Include=\"{Escape(package.Id)}\" Version=\"{Escape(package.Version)}\" />");
        }
        builder.AppendLine("  </ItemGroup>");
        builder.AppendLine("</Project>");
        return builder.ToString();
    }

    internal static IReadOnlyList<string> ParseAndCopy(
        string assetsPath,
        string packageRoot,
        string output,
        IReadOnlyList<ArchivePackage> requested,
        bool verifySignatures = false)
    {
        Directory.CreateDirectory(output);
        using var document = JsonDocument.Parse(File.ReadAllText(assetsPath));
        var root = document.RootElement;
        var folders = root.GetProperty("packageFolders").EnumerateObject().Select(p => p.Name).ToArray();
        if (folders.Length == 0)
            throw new InvalidOperationException("The restore assets file has no package folder.");

        var targets = root.GetProperty("targets").EnumerateObject().FirstOrDefault();
        var libraries = root.TryGetProperty("libraries", out var libs) ? libs : default;
        if (targets.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The restore assets file has no target framework.");

        var requestedIds = new HashSet<string>(requested.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in targets.Value.EnumerateObject())
        {
            var slash = library.Name.LastIndexOf('/');
            if (slash <= 0) continue;
            var id = library.Name[..slash];
            if (HostPackages.Contains(id)) continue;

            var libraryPath = libraries.ValueKind == JsonValueKind.Object
                && libraries.TryGetProperty(library.Name, out var libraryInfo)
                && libraryInfo.TryGetProperty("path", out var pathValue)
                ? pathValue.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(libraryPath)) continue;

            var packageDir = folders
                .Select(folder => Path.Combine(folder, libraryPath))
                .FirstOrDefault(Directory.Exists);
            if (packageDir is null) continue;

            var requestedEntry = requested.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            if (requestedEntry?.Sha256 is { } expected)
                VerifyPackageHash(packageDir, expected, id);
            if (requestedEntry is not null && (verifySignatures || requestedEntry.RequireSignature))
                VerifyPackageSignature(packageDir, id);

            foreach (var assetGroupName in new[] { "compile", "runtime" })
            {
                if (!library.Value.TryGetProperty(assetGroupName, out var assetGroup)
                    || assetGroup.ValueKind != JsonValueKind.Object) continue;
                foreach (var asset in assetGroup.EnumerateObject())
                {
                    if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!asset.Name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)) continue;
                    var source = Path.Combine(packageDir, asset.Name.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(source)) continue;
                    var fileName = Path.GetFileName(source);
                    if (copied.ContainsKey(fileName)) continue;
                    var destination = Path.Combine(output, fileName);
                    File.Copy(source, destination, overwrite: true);
                    copied[fileName] = destination;
                }
            }
        }

        // A package may be requested only for its build assets; make the failure explicit at the caller.
        _ = requestedIds;
        return copied.Values.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void VerifyPackageSignature(string packageDir, string id)
    {
        var nupkg = Directory.EnumerateFiles(packageDir, "*.nupkg", SearchOption.TopDirectoryOnly).FirstOrDefault()
            ?? throw new InvalidDataException($"Package '{id}' was restored without a .nupkg; cannot verify its signature.");

        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = packageDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("nuget");
        start.ArgumentList.Add("verify");
        start.ArgumentList.Add("--all");
        start.ArgumentList.Add(nupkg);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("dotnet nuget verify could not be started.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new InvalidDataException($"Signature verification timed out for package '{id}'.");
        }
        var signatureError = stderr.GetAwaiter().GetResult().Trim();
        var signatureOutput = stdout.GetAwaiter().GetResult().Trim();
        if (process.ExitCode != 0)
        {
            var detail = string.Join(Environment.NewLine, new[] { signatureError, signatureOutput }
                .Where(text => text.Length > 0));
            throw new InvalidDataException(
                $"Package '{id}' failed NuGet signature verification. " + Tail(detail, 2_000));
        }
    }

    private static void VerifyPackageHash(string packageDir, string expected, string id)
    {
        var nupkg = Directory.EnumerateFiles(packageDir, "*.nupkg", SearchOption.TopDirectoryOnly).FirstOrDefault()
            ?? throw new InvalidDataException($"Package '{id}' was restored without a .nupkg; cannot verify sha256.");
        using var stream = File.OpenRead(nupkg);
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Package '{id}' failed sha256 verification ({actual}).");
    }

    private static string Describe(IReadOnlyList<ArchivePackage> packages)
        => string.Join(", ", packages.Select(p => $"{p.Id}/{p.Version}"));

    private static string Escape(string value) => SecurityElement.Escape(value) ?? string.Empty;

    private static string Tail(string text, int max)
        => text.Length <= max ? text : text[^max..];
}

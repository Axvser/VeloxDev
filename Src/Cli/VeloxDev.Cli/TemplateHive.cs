using NuGet.Versioning;

namespace VeloxDev.Cli;

internal sealed record TemplateInstallEntry(
    string Name,
    string? UninstallArgument,
    IReadOnlyList<string> ShortNames);

// 模板引擎的磁盘状态：packages/*.nupkg 是 NuGet 安装，`dotnet new uninstall` 的列表用来找文件夹挂载。
internal sealed class TemplateHive
{
    private readonly bool _custom;

    public TemplateHive(string? customHive)
    {
        _custom = !string.IsNullOrWhiteSpace(customHive);
        HiveRoot = Path.GetFullPath(_custom
            ? ExpandHome(customHive!)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine"));
        PackagesDirectory = Path.Combine(HiveRoot, "packages");
    }

    public string HiveRoot { get; }

    public string PackagesDirectory { get; }

    // 同一包可能留下多个 nupkg；取最高版本作为当前安装版本。
    public IReadOnlyDictionary<string, NuGetVersion> ScanInstalledPackages()
    {
        var result = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(PackagesDirectory)) return result;

        foreach (var file in Directory.EnumerateFiles(PackagesDirectory, "*.nupkg"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            foreach (var package in TemplatePackages.All)
            {
                if (!name.StartsWith(package.PackageId + ".", StringComparison.OrdinalIgnoreCase)) continue;
                var versionText = name[(package.PackageId.Length + 1)..];
                if (!NuGetVersion.TryParse(versionText, out var version)) continue;
                if (!result.TryGetValue(package.PackageId, out var current) || version > current)
                    result[package.PackageId] = version;
            }
        }

        return result;
    }

    public async Task<(IReadOnlyList<TemplateInstallEntry> Entries, string? Warning)> ReadEntriesAsync(
        IDotnetNewRunner runner, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "new", "uninstall" };
        if (_custom)
        {
            arguments.Add("--debug:custom-hive");
            arguments.Add(HiveRoot);
        }

        var result = await runner.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError)
                ? result.StandardOutput.Trim()
                : result.StandardError.Trim();
            return ([], $"cannot list the template hive: {detail}");
        }

        return (ParseEntries(result.StandardOutput), null);
    }

    // 只按缩进和稳定文本解析：项名 3 空格，模板短名与卸载命令 9 空格；标签本身不参与判断。
    internal static IReadOnlyList<TemplateInstallEntry> ParseEntries(string output)
    {
        var entries = new List<TemplateInstallEntry>();
        string? name = null;
        string? uninstall = null;
        var shortNames = new List<string>();

        void Flush()
        {
            if (name is null) return;
            entries.Add(new TemplateInstallEntry(name, uninstall, shortNames.ToArray()));
            name = null;
            uninstall = null;
            shortNames = [];
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            var indent = line.Length - line.TrimStart(' ').Length;
            var text = line.Trim();

            if (indent == 3)
            {
                Flush();
                name = text;
                continue;
            }

            if (name is null) continue;
            if (text.StartsWith("dotnet new uninstall ", StringComparison.Ordinal))
            {
                uninstall = text["dotnet new uninstall ".Length..].Trim();
                continue;
            }

            if (indent >= 9)
            {
                var shortName = ExtractShortName(text);
                if (shortName is not null) shortNames.Add(shortName);
            }
        }

        Flush();
        return entries;
    }

    internal static TemplatePackage? LocalPackageFor(TemplateInstallEntry entry)
    {
        // 包 ID 本身就是 NuGet 安装；同名的文件夹挂载在列表里显示为路径。
        if (TemplatePackages.FindPackageId(entry.Name) is not null) return null;
        foreach (var shortName in entry.ShortNames)
        {
            var package = TemplatePackages.FindShortName(shortName);
            if (package is not null) return package;
        }

        foreach (var package in TemplatePackages.All)
        {
            if (entry.Name.Contains(package.PackageId, StringComparison.OrdinalIgnoreCase))
                return package;
        }

        return null;
    }

    private static string? ExtractShortName(string text)
    {
        var open = text.LastIndexOf('(');
        if (open < 0) return null;
        var close = text.IndexOf(')', open + 1);
        if (close <= open) return null;
        var candidate = text[(open + 1)..close].Trim();
        return candidate.Contains('-') ? candidate : null;
    }

    private static string ExpandHome(string path)
    {
        if (path == "~") return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                path[2..]);
        }
        return path;
    }
}

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VeloxDev.Cli;

// 字节来源是内嵌资源或 GitHub；这里负责 manifest、计划、原子落盘与清理。
internal sealed class SkillsInstaller
{
    internal const string ManifestName = ".veloxdev-skills.json";
    private const int ManifestSchema = 1;
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private readonly GitHubSkillsClient? _client;
    private readonly SkillsOptions _options;
    private readonly string _repo;
    private readonly string _subdir;
    private readonly string _destination;
    private readonly List<string> _warnings = [];

    public SkillsInstaller(GitHubSkillsClient? client, SkillsOptions options)
    {
        _client = client;
        _options = options;
        if (string.IsNullOrWhiteSpace(options.Dest))
            throw new SkillsException("usage", "--dest cannot be empty");
        _repo = ValidateRepo(options.Repo);
        _subdir = GitHubSkillsClient.NormalizeSubdir(options.Subdir);
        _destination = Path.GetFullPath(ExpandHome(options.Dest));
    }

    public async Task<SkillsResult> RunAsync(CancellationToken cancellationToken)
    {
        if (_options.Timeout <= 0)
            throw new SkillsException("usage", "--timeout must be positive");

        var old = LoadManifest(_destination);

        string reference;
        string source;
        string? tree = null;
        string? commit = null;
        Dictionary<string, byte[]> files;
        List<string> skills;
        if (_options.UsesGitHub)
        {
            var client = _client ?? throw new SkillsException("usage", "GitHub source requires an HTTP client");
            (reference, source, tree, commit, files, skills) = await FetchGitHubAsync(client, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // 内嵌来源以 CLI 包版本作为 ref；tree/commit 留空，manifest 首跑会改写一次。
            reference = CliVersion.Numeric;
            source = "embedded";
            var bundled = BundledSkills.Load();
            var selected = SelectSkillFiles(bundled.Keys
                .OrderBy(path => path, StringComparer.Ordinal).ToList());
            skills = selected.Skills;
            files = selected.Files.ToDictionary(path => path, path => bundled[path], StringComparer.Ordinal);
        }

        var plan = BuildPlan(_destination, files, old, reference, tree, commit);
        if (!_options.DryRun && !_options.Check)
            ApplyPlan(_destination, files, plan);

        return new SkillsResult(
            _repo,
            reference,
            _subdir,
            source,
            tree,
            commit,
            _destination,
            _options.DryRun,
            _options.Check,
            _options.Clean,
            skills,
            new SkillsFileChanges(plan.Written, plan.Unchanged, plan.Removed, plan.Stale),
            Path.Combine(_destination, ManifestName),
            plan.ManifestChanged,
            !plan.HasPending,
            _warnings);
    }

    private async Task<(string Reference, string Source, string? Tree, string? Commit,
        Dictionary<string, byte[]> Files, List<string> Skills)> FetchGitHubAsync(
        GitHubSkillsClient client, CancellationToken cancellationToken)
    {
        var (reference, isPrivate, warning) = await client
            .ResolveRefAsync(_repo, _options.Ref, cancellationToken).ConfigureAwait(false);
        if (warning is not null) _warnings.Add(warning);

        var source = "tree";
        string? tree = null;
        string? commit = null;
        Dictionary<string, byte[]> files;
        List<string> skills;
        try
        {
            var listing = await client.ListTreeAsync(_repo, reference, _subdir, cancellationToken)
                .ConfigureAwait(false);
            tree = listing.TreeSha;
            var selected = SelectSkillFiles(listing.Paths);
            skills = selected.Skills;
            files = await client.DownloadFilesAsync(
                _repo, reference, _subdir, selected.Files, isPrivate, cancellationToken).ConfigureAwait(false);
        }
        catch (SkillsException ex) when (ex.Kind != "validation")
        {
            _warnings.Add($"github tree unavailable ({ex.Message}); using the repository tarball");
            source = "tarball";
            try
            {
                var fallback = await client.FetchViaTarballAsync(_repo, reference, _subdir, cancellationToken)
                    .ConfigureAwait(false);
                files = fallback.Files;
                commit = fallback.Commit ?? await client.ResolveCommitAsync(_repo, reference, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SkillsException fallbackEx)
            {
                var hint = client.Token is null ? " (private repositories need GITHUB_TOKEN)" : string.Empty;
                throw new SkillsException(fallbackEx.Kind, fallbackEx.Message + hint);
            }

            var selected = SelectSkillFiles(files.Keys.OrderBy(path => path, StringComparer.Ordinal).ToList());
            skills = selected.Skills;
            files = selected.Files.ToDictionary(path => path, path => files[path], StringComparer.Ordinal);
        }

        return (reference, source, tree, commit, files, skills);
    }

    // 只认 <skill>/SKILL.md 这一层；更深或更浅的 SKILL.md 都不算独立技能。
    internal static (List<string> Files, List<string> Skills) SelectSkillFiles(IReadOnlyList<string> paths)
    {
        var skills = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (!path.EndsWith("/SKILL.md", StringComparison.Ordinal)) continue;
            var slash = path.IndexOf('/');
            if (slash > 0 && path.IndexOf('/', slash + 1) < 0)
                skills.Add(path[..slash]);
        }

        if (skills.Count == 0)
            throw new SkillsException("validation", "no <skill>/SKILL.md found in the downloaded tree");
        if (skills.Contains(ManifestName))
            throw new SkillsException("validation", $"skill directory '{ManifestName}' conflicts with the manifest");

        var files = paths.Where(path => skills.Contains(path.Split('/')[0]))
            .OrderBy(path => path, StringComparer.Ordinal).ToList();
        return (files, skills.OrderBy(name => name, StringComparer.Ordinal).ToList());
    }

    private SkillsPlan BuildPlan(
        string destination,
        IReadOnlyDictionary<string, byte[]> files,
        SkillsManifest? old,
        string reference,
        string? tree,
        string? commit)
    {
        var written = new List<string>();
        var unchanged = new List<string>();
        foreach (var relative in files.Keys.OrderBy(path => path, StringComparer.Ordinal))
        {
            var target = TargetFor(destination, relative);
            if (Directory.Exists(target))
                throw new SkillsException("io", $"destination path is not a regular file: {target}");
            if (File.Exists(target))
            {
                byte[] current;
                try
                {
                    current = File.ReadAllBytes(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new SkillsException("io", $"cannot read {target}: {ex.Message}");
                }

                if (current.AsSpan().SequenceEqual(files[relative]))
                {
                    unchanged.Add(relative);
                    continue;
                }
            }

            written.Add(relative);
        }

        var compatible = old is not null &&
            string.Equals(old.Repo, _repo, StringComparison.Ordinal) &&
            string.Equals(old.Subdir, _subdir, StringComparison.Ordinal);
        if (old is not null && !compatible)
        {
            _warnings.Add(
                $"existing manifest belongs to '{old.Repo}'/'{old.Subdir}'; its files are left untouched");
        }

        var removed = new List<string>();
        var stale = new List<string>();
        if (compatible)
        {
            foreach (var relative in old!.Files)
            {
                if (files.ContainsKey(relative) || relative == ManifestName) continue;
                string target;
                try
                {
                    target = TargetFor(destination, relative);
                }
                catch (SkillsException)
                {
                    _warnings.Add($"manifest entry is unsafe and was ignored: '{relative}'");
                    continue;
                }

                if (File.Exists(target))
                    (_options.Clean ? removed : stale).Add(relative);
            }
        }

        var managed = files.Keys.Concat(stale)
            .OrderBy(path => path, StringComparer.Ordinal).ToList();
        var manifest = new SkillsManifest(
            ManifestSchema, _repo, reference, tree, commit, _subdir, managed);
        var manifestChanged = !ManifestEquals(old, manifest);

        return new SkillsPlan(written, unchanged, removed, stale, manifest, manifestChanged);
    }

    private static void ApplyPlan(string destination, Dictionary<string, byte[]> files, SkillsPlan plan)
    {
        if (File.Exists(destination))
            throw new SkillsException("io", $"destination is not a directory: {destination}");
        try
        {
            Directory.CreateDirectory(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SkillsException("io", $"cannot create {destination}: {ex.Message}");
        }

        foreach (var relative in plan.Written)
            AtomicWrite(TargetFor(destination, relative), files[relative]);
        foreach (var relative in plan.Removed)
        {
            var target = TargetFor(destination, relative);
            try
            {
                File.Delete(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SkillsException("io", $"cannot remove {target}: {ex.Message}");
            }
        }

        if (plan.ManifestChanged)
            AtomicWrite(Path.Combine(destination, ManifestName), ManifestBytes(plan.Manifest));
    }

    private static SkillsManifest? LoadManifest(string destination)
    {
        var path = Path.Combine(destination, ManifestName);
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new SkillsException("parse", $"{path} is not a JSON object; delete it to proceed");

            var files = new List<string>();
            if (!root.TryGetProperty("files", out var filesElement) ||
                filesElement.ValueKind != JsonValueKind.Array)
            {
                throw new SkillsException("parse", $"{path} has no valid 'files' list; delete it to proceed");
            }
            foreach (var item in filesElement.EnumerateArray())
            {
                var value = item.GetString();
                if (string.IsNullOrWhiteSpace(value))
                    throw new SkillsException("parse", $"{path} has no valid 'files' list; delete it to proceed");
                files.Add(value);
            }

            return new SkillsManifest(
                ReadInt(root, "schema") ?? 0,
                ReadString(root, "repo") ?? string.Empty,
                ReadString(root, "ref") ?? string.Empty,
                ReadString(root, "tree"),
                ReadString(root, "commit"),
                ReadString(root, "subdir") ?? string.Empty,
                files);
        }
        catch (SkillsException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new SkillsException("parse", $"cannot read {path}: {ex.Message}; delete it to proceed");
        }
    }

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;

    private static bool ManifestEquals(SkillsManifest? left, SkillsManifest right)
    {
        if (left is null) return false;
        return left.Schema == right.Schema &&
            string.Equals(left.Repo, right.Repo, StringComparison.Ordinal) &&
            string.Equals(left.Ref, right.Ref, StringComparison.Ordinal) &&
            string.Equals(left.Tree, right.Tree, StringComparison.Ordinal) &&
            string.Equals(left.Commit, right.Commit, StringComparison.Ordinal) &&
            string.Equals(left.Subdir, right.Subdir, StringComparison.Ordinal) &&
            left.Files.ToHashSet(StringComparer.Ordinal).SetEquals(right.Files);
    }

    private static byte[] ManifestBytes(SkillsManifest manifest)
    {
        var payload = new
        {
            commit = manifest.Commit,
            files = manifest.Files,
            @ref = manifest.Ref,
            repo = manifest.Repo,
            schema = manifest.Schema,
            subdir = manifest.Subdir,
            tree = manifest.Tree,
        };
        var json = JsonSerializer.Serialize(payload, IndentedJson);
        return Encoding.UTF8.GetBytes(json + "\n");
    }

    private static string TargetFor(string destination, string relative)
    {
        var normalized = GitHubSkillsClient.ValidateRel(relative);
        var target = Path.GetFullPath(Path.Combine(
            destination, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var relativeToDestination = Path.GetRelativePath(destination, target);
        if (Path.IsPathRooted(relativeToDestination) ||
            relativeToDestination == ".." ||
            relativeToDestination.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new SkillsException("validation", $"remote path escapes destination: '{relative}'");
        }
        return target;
    }

    private static void AtomicWrite(string target, byte[] data)
    {
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SkillsException("io", $"cannot create {directory}: {ex.Message}");
            }
        }

        var temp = Path.Combine(directory ?? ".", $".veloxdev-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw new SkillsException("io", $"cannot write {target}: {ex.Message}");
        }
    }

    private static string ValidateRepo(string value)
    {
        var text = value.Trim();
        if (!Regex.IsMatch(text, "^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
            throw new SkillsException("usage", "--repo must be owner/name");
        return text;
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

internal sealed record SkillsManifest(
    int Schema,
    string Repo,
    string Ref,
    string? Tree,
    string? Commit,
    string Subdir,
    IReadOnlyList<string> Files);

internal sealed record SkillsPlan(
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Unchanged,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Stale,
    SkillsManifest Manifest,
    bool ManifestChanged)
{
    public bool HasPending => Written.Count > 0 || Removed.Count > 0 || Stale.Count > 0 || ManifestChanged;
}

internal sealed record SkillsFileChanges(
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Unchanged,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Stale);

internal sealed record SkillsResult(
    string Repo,
    string Ref,
    string Subdir,
    string Source,
    string? Tree,
    string? Commit,
    string Destination,
    bool DryRun,
    bool Check,
    bool Clean,
    IReadOnlyList<string> Skills,
    SkillsFileChanges Files,
    string ManifestPath,
    bool ManifestChanged,
    bool UpToDate,
    IReadOnlyList<string> Warnings);

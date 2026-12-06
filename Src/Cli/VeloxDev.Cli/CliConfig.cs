using System.Text.Json;

namespace VeloxDev.Cli;

// 启动配置文件的内容。可空字段表示该文件没有给出这个键；列表只累积，合并时保持低优先级在前。
internal sealed class CliConfig
{
    public string? Archive { get; set; }
    public string? Manifest { get; set; }
    public string? RootType { get; set; }
    public List<string> Assemblies { get; } = [];
    public string? Workspace { get; set; }
    public bool? Restore { get; set; }
    public List<string> RestoreSources { get; } = [];
    public bool? VerifyPackageSignatures { get; set; }
    public bool? StrictSecurity { get; set; }
    public bool? StrictPluginVersions { get; set; }
    public string? PluginAllowlist { get; set; }
    public List<string> PluginSigners { get; } = [];
    public bool? SingleArchive { get; set; }
    public bool? NoAssemblyCopy { get; set; }
    public bool? NoRunCsv { get; set; }
    public bool? AllowExecution { get; set; }
    public bool? InProcessExecution { get; set; }
    public List<string> AllowedCommands { get; } = [];
    public List<string> AllowedTools { get; } = [];
    public List<string> DeniedTools { get; } = [];
    public bool? ReadOnly { get; set; }
    public bool? Http { get; set; }
    public string? HttpHost { get; set; }
    public int? HttpPort { get; set; }
    public string? HttpToken { get; set; }
    public string? HttpTokenFile { get; set; }
    public int? HttpMaxBodyBytes { get; set; }
    public int? HttpRateLimit { get; set; }
    public string? HttpCert { get; set; }
    public string? HttpCertPassword { get; set; }
    public string? HttpCertPem { get; set; }
    public string? HttpKeyPem { get; set; }
    public bool? Metrics { get; set; }
    public string? AuditFile { get; set; }
    public int? MaxResultChars { get; set; }
    public int? MaxConcurrentRuns { get; set; }
    public int? WorkerKillGraceMs { get; set; }
    public int? WorkerMaxMemoryMb { get; set; }
    public int? SaveLockTimeoutMs { get; set; }
    public int? RedirectOnError { get; set; }
    public string? CheckpointFile { get; set; }
    public string? LogFile { get; set; }
    public CliLogLevel? LogLevel { get; set; }
    public bool? LogJson { get; set; }

    // 实际读入的文件，按优先级从低到高。诊断只报路径，不回显内容。
    public List<string> Files { get; } = [];

    // 自动发现的项目配置的信任状态；用户级与显式 --config 不进入这里。
    public ProjectConfigState ProjectConfig { get; set; } = ProjectConfigState.None;

    // 记录危险的键是否出现过；仅凭可空值判断不出 `"restoreSources": []` 这种空列表。
    private readonly HashSet<string> _dangerousKeysPresent = new(StringComparer.Ordinal);

    public void MarkDangerousKey(string key) => _dangerousKeysPresent.Add(key);

    // 未信任的项目配置在合并前调用：清空危险项并返回被拒绝的键名。
    public List<string> StripDangerousKeys()
    {
        var removed = new List<string>();
        foreach (var key in DangerousKeyNames)
        {
            if (!_dangerousKeysPresent.Contains(key)) continue;
            removed.Add(key);
            switch (key)
            {
                case "assemblies": Assemblies.Clear(); break;
                case "restore": Restore = null; break;
                case "restoreSources": RestoreSources.Clear(); break;
                case "allowExecution": AllowExecution = null; break;
                case "inProcessExecution": InProcessExecution = null; break;
                case "pluginAllowlist": PluginAllowlist = null; break;
                case "pluginSigners": PluginSigners.Clear(); break;
            }
        }

        _dangerousKeysPresent.Clear();
        return removed;
    }

    private static readonly string[] DangerousKeyNames =
    [
        "assemblies",
        "restore",
        "restoreSources",
        "allowExecution",
        "inProcessExecution",
        "pluginAllowlist",
        "pluginSigners",
    ];

    public void MergeFrom(CliConfig other)
    {
        Archive = other.Archive ?? Archive;
        Manifest = other.Manifest ?? Manifest;
        RootType = other.RootType ?? RootType;
        Workspace = other.Workspace ?? Workspace;
        Restore = other.Restore ?? Restore;
        VerifyPackageSignatures = other.VerifyPackageSignatures ?? VerifyPackageSignatures;
        StrictSecurity = other.StrictSecurity ?? StrictSecurity;
        StrictPluginVersions = other.StrictPluginVersions ?? StrictPluginVersions;
        PluginAllowlist = other.PluginAllowlist ?? PluginAllowlist;
        SingleArchive = other.SingleArchive ?? SingleArchive;
        NoAssemblyCopy = other.NoAssemblyCopy ?? NoAssemblyCopy;
        NoRunCsv = other.NoRunCsv ?? NoRunCsv;
        AllowExecution = other.AllowExecution ?? AllowExecution;
        InProcessExecution = other.InProcessExecution ?? InProcessExecution;
        ReadOnly = other.ReadOnly ?? ReadOnly;
        Http = other.Http ?? Http;
        HttpHost = other.HttpHost ?? HttpHost;
        HttpPort = other.HttpPort ?? HttpPort;
        HttpToken = other.HttpToken ?? HttpToken;
        HttpTokenFile = other.HttpTokenFile ?? HttpTokenFile;
        HttpMaxBodyBytes = other.HttpMaxBodyBytes ?? HttpMaxBodyBytes;
        HttpRateLimit = other.HttpRateLimit ?? HttpRateLimit;
        HttpCert = other.HttpCert ?? HttpCert;
        HttpCertPassword = other.HttpCertPassword ?? HttpCertPassword;
        HttpCertPem = other.HttpCertPem ?? HttpCertPem;
        HttpKeyPem = other.HttpKeyPem ?? HttpKeyPem;
        Metrics = other.Metrics ?? Metrics;
        AuditFile = other.AuditFile ?? AuditFile;
        MaxResultChars = other.MaxResultChars ?? MaxResultChars;
        MaxConcurrentRuns = other.MaxConcurrentRuns ?? MaxConcurrentRuns;
        WorkerKillGraceMs = other.WorkerKillGraceMs ?? WorkerKillGraceMs;
        WorkerMaxMemoryMb = other.WorkerMaxMemoryMb ?? WorkerMaxMemoryMb;
        SaveLockTimeoutMs = other.SaveLockTimeoutMs ?? SaveLockTimeoutMs;
        RedirectOnError = other.RedirectOnError ?? RedirectOnError;
        CheckpointFile = other.CheckpointFile ?? CheckpointFile;
        LogFile = other.LogFile ?? LogFile;
        LogLevel = other.LogLevel ?? LogLevel;
        LogJson = other.LogJson ?? LogJson;

        Assemblies.AddRange(other.Assemblies);
        RestoreSources.AddRange(other.RestoreSources);
        PluginSigners.AddRange(other.PluginSigners);
        AllowedCommands.AddRange(other.AllowedCommands);
        AllowedTools.AddRange(other.AllowedTools);
        DeniedTools.AddRange(other.DeniedTools);
    }
}

// 自动发现的项目配置的来源与信任状态；显式 --config 与用户级配置不产生这个状态。
internal sealed record ProjectConfigState(string? File, bool Trusted, IReadOnlyList<string> IgnoredKeys)
{
    public static ProjectConfigState None { get; } = new(null, false, []);

    public bool WasIgnored => IgnoredKeys.Count > 0;

    public IReadOnlyList<string> Warnings => WasIgnored
        ?
        [
            $"Ignored {string.Join(", ", IgnoredKeys)} from the untrusted project config {File}. " +
            "Pass --trust-project-config or set VELOXDEV_TRUST_PROJECT_CONFIG=1 to allow them.",
        ]
        : [];
}

// 启动配置的发现、读取与合并。发现顺序固定：用户级 -> 项目级 -> --config。
internal static class CliConfigLoader
{
    public const string ProjectFileName = "veloxdev.json";
    public const string ConfigDirectoryName = ".veloxdev";
    public const string ConfigFileName = "config.json";
    public const string WorkerEnvironmentVariable = "VELOXDEV_WORKER";
    public const string TrustProjectConfigEnvironmentVariable = "VELOXDEV_TRUST_PROJECT_CONFIG";

    // startDirectory/userProfile 只在测试里显式传入；宿主使用进程工作目录与真实用户目录。
    public static CliConfig Load(string[] args, string? startDirectory = null, string? userProfile = null)
    {
        var explicitPath = FindExplicitPath(args);
        var noConfig = HasFlag(args, "--no-config");

        if (noConfig && explicitPath is not null)
            throw new CliUsageException("--no-config cannot be combined with --config.");

        // worker 由父进程完全决定选项；环境变量是 --no-config 之外的第二道保险。
        if (noConfig || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(WorkerEnvironmentVariable)))
            return new CliConfig();

        string? explicitFull = null;
        if (explicitPath is not null)
        {
            explicitFull = Path.GetFullPath(explicitPath);
            if (!File.Exists(explicitFull))
                throw new CliUsageException($"The config file was not found: {explicitFull}");
        }

        // 用户级与显式文件由操作者命名，天然可信；只有向上发现的项目配置需要显式授权。
        var trustProject = HasFlag(args, "--trust-project-config")
            || IsEnvironmentFlagEnabled(TrustProjectConfigEnvironmentVariable);

        var config = new CliConfig();
        var seen = new HashSet<string>(PathComparer);

        void LoadFile(string path, bool? projectTrust = null)
        {
            var full = Path.GetFullPath(path);
            if (!seen.Add(full)) return;

            var layer = ParseFile(full);
            var ignored = new List<string>();
            if (projectTrust is false) ignored = layer.StripDangerousKeys();
            if (projectTrust is not null)
                config.ProjectConfig = new ProjectConfigState(full, projectTrust.Value, ignored);

            config.MergeFrom(layer);
            config.Files.Add(full);
        }

        if (UserConfigPath(userProfile) is { } user)
            LoadFile(user);

        var root = Path.GetFullPath(startDirectory ?? Directory.GetCurrentDirectory());
        if (FindProjectConfig(root) is { } project)
        {
            var projectFull = Path.GetFullPath(project);

            // 操作者用 --config 指向同一个文件时，显式命名本身就是授权。
            var trusted = trustProject
                || (explicitFull is not null && PathComparer.Equals(projectFull, explicitFull));
            LoadFile(projectFull, trusted);
        }

        if (explicitFull is not null)
            LoadFile(explicitFull);

        return config;
    }

    private static bool IsEnvironmentFlagEnabled(string name)
        => string.Equals(Environment.GetEnvironmentVariable(name), "1", StringComparison.Ordinal);

    private static StringComparer PathComparer
        => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool HasFlag(string[] args, string name)
        => args.Any(argument => string.Equals(argument, name, StringComparison.Ordinal));

    // 取第一个 --config；Parse 稍后会消费同一个值，避免把它当成未知选项。
    private static string? FindExplicitPath(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (string.Equals(raw, "--config", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length)
                    throw new CliUsageException("Option '--config' requires a path.");
                return args[++i];
            }

            if (raw.StartsWith("--config=", StringComparison.Ordinal))
                return raw["--config=".Length..];
        }

        return null;
    }

    private static string? UserConfigPath(string? userProfile)
    {
        var home = userProfile;
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME");
        if (string.IsNullOrWhiteSpace(home)) return null;

        var path = Path.Combine(home, ConfigDirectoryName, ConfigFileName);
        return File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    // 同一目录同时存在两种名字时 veloxdev.json 优先；搜索在第一个命中的目录停止。
    private static string? FindProjectConfig(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var direct = Path.Combine(directory.FullName, ProjectFileName);
            if (File.Exists(direct)) return direct;

            var nested = Path.Combine(directory.FullName, ConfigDirectoryName, ConfigFileName);
            if (File.Exists(nested)) return nested;
        }

        return null;
    }

    private static CliConfig ParseFile(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            throw new CliUsageException($"The config file could not be read: {path}. {ex.Message}");
        }

        JsonDocument document;
        try
        {
            // Claude Code 风格的 settings 常带注释与尾逗号，这里按同样的宽松度读取。
            document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            throw new CliUsageException($"The config file is not valid JSON: {path} ({ex.Message})");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new CliUsageException($"The config file must contain a JSON object: {path}");

            var config = new CliConfig();
            var directory = Path.GetDirectoryName(path) ?? Directory.GetCurrentDirectory();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var property in document.RootElement.EnumerateObject())
            {
                var key = property.Name;
                var normalized = NormalizeKey(key);
                if (!seen.Add(normalized))
                    throw new CliUsageException($"Config key '{key}' appears more than once in {path}.");

                if (normalized == "$schema") continue;

                Read(config, normalized, key, property.Value, path, directory);
            }

            return config;
        }
    }

    private static void Read(
        CliConfig config, string normalized, string key, JsonElement value, string file, string directory)
    {
        switch (normalized)
        {
            case "archive":
                config.Archive = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "manifest":
                config.Manifest = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "roottype":
                config.RootType = ReadString(value, key, file);
                break;
            case "assemblies":
                config.MarkDangerousKey("assemblies");
                foreach (var item in ReadStringArray(value, key, file))
                    config.Assemblies.Add(ResolvePath(item, directory, key, file));
                break;
            case "workspace":
                config.Workspace = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "restore":
                config.MarkDangerousKey("restore");
                config.Restore = ReadBool(value, key, file);
                break;
            case "restoresources":
                config.MarkDangerousKey("restoreSources");
                config.RestoreSources.AddRange(ReadStringArray(value, key, file));
                break;
            case "verifypackagesignatures":
                config.VerifyPackageSignatures = ReadBool(value, key, file);
                break;
            case "strictsecurity":
                config.StrictSecurity = ReadBool(value, key, file);
                break;
            case "strictpluginversions":
                config.StrictPluginVersions = ReadBool(value, key, file);
                break;
            case "pluginallowlist":
                config.MarkDangerousKey("pluginAllowlist");
                config.PluginAllowlist = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "pluginsigners":
                config.MarkDangerousKey("pluginSigners");
                foreach (var item in ReadStringArray(value, key, file))
                    config.PluginSigners.Add(ReadSigner(item, key, file));
                break;
            case "singlearchive":
                config.SingleArchive = ReadBool(value, key, file);
                break;
            case "noassemblycopy":
                config.NoAssemblyCopy = ReadBool(value, key, file);
                break;
            case "noruncsv":
                config.NoRunCsv = ReadBool(value, key, file);
                break;
            case "allowexecution":
                config.MarkDangerousKey("allowExecution");
                config.AllowExecution = ReadBool(value, key, file);
                break;
            case "inprocessexecution":
                config.MarkDangerousKey("inProcessExecution");
                config.InProcessExecution = ReadBool(value, key, file);
                break;
            case "allowedcommands":
                config.AllowedCommands.AddRange(ReadStringArray(value, key, file));
                break;
            case "allowedtools":
                config.AllowedTools.AddRange(ReadStringArray(value, key, file));
                break;
            case "deniedtools":
                config.DeniedTools.AddRange(ReadStringArray(value, key, file));
                break;
            case "readonly":
                config.ReadOnly = ReadBool(value, key, file);
                break;
            case "http":
                config.Http = ReadBool(value, key, file);
                break;
            case "httphost":
                config.HttpHost = ReadString(value, key, file);
                if (string.IsNullOrWhiteSpace(config.HttpHost))
                    throw Invalid(key, file, "cannot be empty.");
                break;
            case "httpport":
                config.HttpPort = ReadInt(value, key, file);
                if (config.HttpPort is < 1 or > 65535)
                    throw Invalid(key, file, "must be between 1 and 65535.");
                break;
            case "httptoken":
                config.HttpToken = ReadString(value, key, file);
                break;
            case "httptokenfile":
                config.HttpTokenFile = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "httpmaxbodybytes":
                config.HttpMaxBodyBytes = ReadInt(value, key, file);
                if (config.HttpMaxBodyBytes < 1)
                    throw Invalid(key, file, "must be at least 1.");
                break;
            case "httpratelimit":
                config.HttpRateLimit = ReadInt(value, key, file);
                if (config.HttpRateLimit < 0)
                    throw Invalid(key, file, "cannot be negative (0 = off).");
                break;
            case "httpcert":
                config.HttpCert = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "httpcertpassword":
                config.HttpCertPassword = ReadString(value, key, file);
                break;
            case "httpcertpem":
                config.HttpCertPem = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "httpkeypem":
                config.HttpKeyPem = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "metrics":
                config.Metrics = ReadBool(value, key, file);
                break;
            case "auditfile":
                config.AuditFile = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "maxresultchars":
                config.MaxResultChars = ReadInt(value, key, file);
                if (config.MaxResultChars < 0)
                    throw Invalid(key, file, "cannot be negative (0 = no cap).");
                break;
            case "maxconcurrentruns":
                config.MaxConcurrentRuns = ReadInt(value, key, file);
                if (config.MaxConcurrentRuns < 0)
                    throw Invalid(key, file, "cannot be negative (0 = unlimited).");
                break;
            case "workerkillgracems":
                config.WorkerKillGraceMs = ReadInt(value, key, file);
                if (config.WorkerKillGraceMs < 0)
                    throw Invalid(key, file, "cannot be negative.");
                break;
            case "workermaxmemorymb":
                config.WorkerMaxMemoryMb = ReadInt(value, key, file);
                if (config.WorkerMaxMemoryMb < 1)
                    throw Invalid(key, file, "must be at least 1.");
                break;
            case "savelocktimeoutms":
                config.SaveLockTimeoutMs = ReadInt(value, key, file);
                if (config.SaveLockTimeoutMs < 0)
                    throw Invalid(key, file, "cannot be negative.");
                break;
            case "redirectonerror":
                config.RedirectOnError = ReadInt(value, key, file);
                break;
            case "checkpointfile":
                config.CheckpointFile = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "logfile":
                config.LogFile = ResolvePath(ReadString(value, key, file), directory, key, file);
                break;
            case "loglevel":
                config.LogLevel = ReadLogLevel(ReadString(value, key, file), key, file);
                break;
            case "logformat":
                config.LogJson = ReadLogFormat(ReadString(value, key, file), key, file);
                break;
            default:
                throw new CliUsageException(
                    $"Unknown config key '{key}' in {file}. " +
                    "Remove it or check the spelling; config keys must match an option documented in the README.");
        }
    }

    // 键名容忍 camelCase、PascalCase 与 kebab-case；$schema 保持原样。
    private static string NormalizeKey(string key)
        => key == "$schema"
            ? key
            : key.Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace("_", string.Empty, StringComparison.Ordinal)
                .ToLowerInvariant();

    private static string ReadString(JsonElement value, string key, string file)
        => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Null => throw Invalid(key, file, "must be a string; null is not accepted."),
            _ => throw Invalid(key, file, "must be a string."),
        };

    private static bool ReadBool(JsonElement value, string key, string file)
        => value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(key, file, "must be true or false."),
        };

    private static int ReadInt(JsonElement value, string key, string file)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : throw Invalid(key, file, "must be a 32-bit integer.");

    private static List<string> ReadStringArray(JsonElement value, string key, string file)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw Invalid(key, file, "must be an array of strings.");

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw Invalid(key, file, "must be an array of strings.");
            var text = item.GetString();
            if (string.IsNullOrWhiteSpace(text))
                throw Invalid(key, file, "contains an empty string.");
            items.Add(text.Trim());
        }

        return items;
    }

    private static string ReadSigner(string value, string key, string file)
    {
        try
        {
            return PluginTrustPolicy.NormalizeThumbprint(value);
        }
        catch (CliUsageException ex)
        {
            throw Invalid(key, file, ex.Message);
        }
    }

    private static CliLogLevel ReadLogLevel(string value, string key, string file)
        => value.ToLowerInvariant() switch
        {
            "trace" => CliLogLevel.Trace,
            "debug" => CliLogLevel.Debug,
            "info" => CliLogLevel.Info,
            "warn" or "warning" => CliLogLevel.Warn,
            "error" => CliLogLevel.Error,
            _ => throw Invalid(key, file, "expects trace, debug, info, warn or error."),
        };

    private static bool ReadLogFormat(string value, string key, string file)
        => value.ToLowerInvariant() switch
        {
            "text" => false,
            "json" => true,
            _ => throw Invalid(key, file, "expects text or json."),
        };

    // 配置里的路径以该配置文件所在目录为基准，而不是进程工作目录。
    private static string ResolvePath(string value, string directory, string key, string file)
    {
        try
        {
            return Path.GetFullPath(value, directory);
        }
        catch (Exception ex)
        {
            throw Invalid(key, file, $"is not a valid path: {ex.Message}");
        }
    }

    private static CliUsageException Invalid(string key, string file, string message)
        => new($"Config key '{key}' in {file} {message}");
}

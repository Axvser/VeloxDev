using System.Text.Json;

namespace VeloxDev.Cli;

/// <summary>The optional startup file read by the <c>mcp</c> command.</summary>
/// <remarks>
/// This is a host file only: it cannot name an archive, a manifest or a component assembly. Command-line options
/// override scalar values; list options are merged with config values first. Paths are resolved relative to the
/// config file's directory. There is no inline token field — a token file is the only accepted secret.
/// </remarks>
internal sealed class HostConfig
{
    private static readonly HashSet<string> KnownKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "$schema",
        "workspace", "sandbox", "dockerImage",
        "taskMemoryMb", "taskCpuPercent", "taskMaxProcesses", "taskMaxOpenFiles",
        "maxTaskWorkers", "taskIdleMinutes", "taskStartTimeoutMs", "taskCallTimeoutMs",
        "taskMaxFailures", "maxTasks", "importRoots",
        "allowExecution", "allowedCommands", "readOnly", "allowedTools", "deniedTools",
        "metrics", "maxResultChars", "strictSecurity", "strictPluginVersions",
        "pluginAllowlist", "pluginSigners",
        "http", "httpHost", "httpPort", "httpTokenFile", "httpTokenSubject",
        "httpCredentialsFile", "httpMaxBodyBytes", "httpRateLimit",
        "httpAuthMaxFailures", "httpAuthFailureWindowSeconds", "httpTrustedProxies",
        "httpCert", "httpCertPassword", "httpCertPasswordFile", "httpCertPem", "httpKeyPem",
        "httpTlsMinVersion", "httpClientCa", "httpClientCertThumbprints", "httpClientScopes",
        "oidcIssuer", "oidcAudience", "oidcJwks", "oidcScopePrefix",
        "auditFile", "auditOtlpEndpoint",
        "logLevel", "logFormat",
    };

    public string? Workspace { get; private init; }
    public string? Sandbox { get; private init; }
    public string? DockerImage { get; private init; }
    public int? TaskMemoryMb { get; private init; }
    public int? TaskCpuPercent { get; private init; }
    public int? TaskMaxProcesses { get; private init; }
    public int? TaskMaxOpenFiles { get; private init; }
    public int? MaxTaskWorkers { get; private init; }
    public int? TaskIdleMinutes { get; private init; }
    public int? TaskStartTimeoutMs { get; private init; }
    public int? TaskCallTimeoutMs { get; private init; }
    public int? TaskMaxFailures { get; private init; }
    public int? MaxTasks { get; private init; }
    public IReadOnlyList<string> ImportRoots { get; private init; } = [];
    public bool? AllowExecution { get; private init; }
    public IReadOnlyList<string> AllowedCommands { get; private init; } = [];
    public bool? ReadOnly { get; private init; }
    public IReadOnlyList<string> AllowedTools { get; private init; } = [];
    public IReadOnlyList<string> DeniedTools { get; private init; } = [];
    public bool? Metrics { get; private init; }
    public int? MaxResultChars { get; private init; }
    public bool? StrictSecurity { get; private init; }
    public bool? StrictPluginVersions { get; private init; }
    public string? PluginAllowlist { get; private init; }
    public IReadOnlyList<string> PluginSigners { get; private init; } = [];
    public bool? Http { get; private init; }
    public string? HttpHost { get; private init; }
    public int? HttpPort { get; private init; }
    public string? HttpTokenFile { get; private init; }
    public string? HttpTokenSubject { get; private init; }
    public string? HttpCredentialsFile { get; private init; }
    public int? HttpMaxBodyBytes { get; private init; }
    public int? HttpRateLimit { get; private init; }
    public int? HttpAuthMaxFailures { get; private init; }
    public int? HttpAuthFailureWindowSeconds { get; private init; }
    public IReadOnlyList<string> HttpTrustedProxies { get; private init; } = [];
    public string? HttpCert { get; private init; }
    public string? HttpCertPassword { get; private init; }
    public string? HttpCertPasswordFile { get; private init; }
    public string? HttpCertPem { get; private init; }
    public string? HttpKeyPem { get; private init; }
    public string? HttpTlsMinVersion { get; private init; }
    public string? HttpClientCa { get; private init; }
    public IReadOnlyList<string> HttpClientCertThumbprints { get; private init; } = [];
    public string? HttpClientScopes { get; private init; }
    public string? OidcIssuer { get; private init; }
    public string? OidcAudience { get; private init; }
    public string? OidcJwks { get; private init; }
    public string? OidcScopePrefix { get; private init; }
    public string? AuditFile { get; private init; }
    public string? AuditOtlpEndpoint { get; private init; }
    public string? LogLevel { get; private init; }
    public string? LogFormat { get; private init; }

    /// <summary>The full path the config was read from.</summary>
    public string Path { get; private init; } = "";

    /// <summary>Reads and validates one host config file.</summary>
    /// <exception cref="CliUsageException">The file is missing, malformed or contains an unknown key.</exception>
    public static HostConfig Load(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new CliUsageException($"Host config was not found: {full}");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(full), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (JsonException ex)
        {
            throw new CliUsageException($"Host config '{full}' is not valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new CliUsageException($"Host config '{full}' must be a JSON object.");

            foreach (var property in root.EnumerateObject())
            {
                if (!KnownKeys.Contains(property.Name))
                    throw new CliUsageException($"Unknown host config key '{property.Name}' in '{full}'.");
            }

            var directory = System.IO.Path.GetDirectoryName(full)
                ?? throw new CliUsageException($"Host config '{full}' has no directory.");

            return new HostConfig
            {
                Path = full,
                Workspace = ResolvePath(directory, ReadString(root, "workspace")),
                Sandbox = ReadString(root, "sandbox"),
                DockerImage = ReadString(root, "dockerImage"),
                TaskMemoryMb = ReadInt(root, "taskMemoryMb", minimum: 1),
                TaskCpuPercent = ReadInt(root, "taskCpuPercent", 1, 100),
                TaskMaxProcesses = ReadInt(root, "taskMaxProcesses", minimum: 1),
                TaskMaxOpenFiles = ReadInt(root, "taskMaxOpenFiles", minimum: 1),
                MaxTaskWorkers = ReadInt(root, "maxTaskWorkers", minimum: 1),
                TaskIdleMinutes = ReadInt(root, "taskIdleMinutes", minimum: 1),
                TaskStartTimeoutMs = ReadInt(root, "taskStartTimeoutMs", minimum: 1),
                TaskCallTimeoutMs = ReadInt(root, "taskCallTimeoutMs", minimum: 1),
                TaskMaxFailures = ReadInt(root, "taskMaxFailures", minimum: 1),
                MaxTasks = ReadInt(root, "maxTasks", minimum: 1),
                ImportRoots = [.. ReadStrings(root, "importRoots").Select(value => ResolvePath(directory, value)!)],
                AllowExecution = ReadBool(root, "allowExecution"),
                AllowedCommands = ReadStrings(root, "allowedCommands"),
                ReadOnly = ReadBool(root, "readOnly"),
                AllowedTools = ReadStrings(root, "allowedTools"),
                DeniedTools = ReadStrings(root, "deniedTools"),
                Metrics = ReadBool(root, "metrics"),
                MaxResultChars = ReadInt(root, "maxResultChars", minimum: 0),
                StrictSecurity = ReadBool(root, "strictSecurity"),
                StrictPluginVersions = ReadBool(root, "strictPluginVersions"),
                PluginAllowlist = ResolvePath(directory, ReadString(root, "pluginAllowlist")),
                PluginSigners = ReadStrings(root, "pluginSigners"),
                Http = ReadBool(root, "http"),
                HttpHost = ReadString(root, "httpHost"),
                HttpPort = ReadInt(root, "httpPort", 1, 65535),
                HttpTokenFile = ResolvePath(directory, ReadString(root, "httpTokenFile")),
                HttpTokenSubject = ReadString(root, "httpTokenSubject"),
                HttpCredentialsFile = ResolvePath(directory, ReadString(root, "httpCredentialsFile")),
                HttpMaxBodyBytes = ReadInt(root, "httpMaxBodyBytes", minimum: 1),
                HttpRateLimit = ReadInt(root, "httpRateLimit", minimum: 0),
                HttpAuthMaxFailures = ReadInt(root, "httpAuthMaxFailures", minimum: 1),
                HttpAuthFailureWindowSeconds = ReadInt(root, "httpAuthFailureWindowSeconds", minimum: 1),
                HttpTrustedProxies = ReadStrings(root, "httpTrustedProxies"),
                HttpCert = ResolvePath(directory, ReadString(root, "httpCert")),
                HttpCertPassword = ReadString(root, "httpCertPassword"),
                HttpCertPasswordFile = ResolvePath(directory, ReadString(root, "httpCertPasswordFile")),
                HttpCertPem = ResolvePath(directory, ReadString(root, "httpCertPem")),
                HttpKeyPem = ResolvePath(directory, ReadString(root, "httpKeyPem")),
                HttpTlsMinVersion = ReadString(root, "httpTlsMinVersion"),
                HttpClientCa = ResolvePath(directory, ReadString(root, "httpClientCa")),
                HttpClientCertThumbprints = ReadStrings(root, "httpClientCertThumbprints"),
                HttpClientScopes = ReadString(root, "httpClientScopes"),
                OidcIssuer = ReadString(root, "oidcIssuer"),
                OidcAudience = ReadString(root, "oidcAudience"),
                OidcJwks = ReadString(root, "oidcJwks"),
                OidcScopePrefix = ReadString(root, "oidcScopePrefix"),
                AuditFile = ResolvePath(directory, ReadString(root, "auditFile")),
                AuditOtlpEndpoint = ReadString(root, "auditOtlpEndpoint"),
                LogLevel = ReadString(root, "logLevel"),
                LogFormat = ReadString(root, "logFormat"),
            };
        }
    }

    private static string? ResolvePath(string directory, string? value)
        => string.IsNullOrWhiteSpace(value) ? null : System.IO.Path.GetFullPath(value, directory);

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!TryGet(root, name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new CliUsageException($"Host config key '{name}' must be a string.");
        return value.GetString();
    }

    private static int? ReadInt(JsonElement root, string name, int? minimum = null, int? maximum = null)
    {
        if (!TryGet(root, name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new CliUsageException($"Host config key '{name}' must be an integer.");
        if (minimum is { } min && number < min)
            throw new CliUsageException($"Host config key '{name}' must be at least {min}.");
        if (maximum is { } max && number > max)
            throw new CliUsageException($"Host config key '{name}' must be at most {max}.");
        return number;
    }

    private static bool? ReadBool(JsonElement root, string name)
    {
        if (!TryGet(root, name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new CliUsageException($"Host config key '{name}' must be a boolean."),
        };
    }

    private static List<string> ReadStrings(JsonElement root, string name)
    {
        if (!TryGet(root, name, out var value)) return [];
        if (value.ValueKind != JsonValueKind.Array)
            throw new CliUsageException($"Host config key '{name}' must be an array of strings.");

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw new CliUsageException($"Host config key '{name}' must contain non-empty strings.");
            items.Add(item.GetString()!.Trim());
        }

        return items;
    }
}

using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace VeloxDev.Cli;

/// <summary>The plugin trust picture reported by the diagnostics tools.</summary>
internal sealed record PluginTrustDescription(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("allowlist")] string? Allowlist,
    [property: JsonPropertyName("signerCount")] int SignerCount,
    [property: JsonPropertyName("enforced")] bool Enforced)
{
    /// <summary>The value reported when no trust option was configured.</summary>
    public static PluginTrustDescription None { get; } = new("none", null, 0, false);
}

/// <summary>
/// The host-side policy that decides whether a plugin file may be loaded: a SHA-256 allowlist, an Authenticode
/// signer allowlist, or both.
/// <para>
/// This policy is host input. The archive manifest is untrusted — it may name assemblies, but it may not decide
/// which hashes or signers are trusted. With neither option the loader behaves as before and verifies nothing.
/// </para>
/// </summary>
internal sealed class PluginTrustPolicy
{
    private readonly HashSet<string> _hashes;
    private readonly IReadOnlyList<string> _signers;
    private readonly string _mode;

    private PluginTrustPolicy(string? allowlistPath, HashSet<string> hashes, IReadOnlyList<string> signers)
    {
        AllowlistPath = allowlistPath;
        _hashes = hashes;
        _signers = signers;
        _mode = allowlistPath is not null
            ? signers.Count > 0 ? "hash+signature" : "hash"
            : signers.Count > 0 ? "signature" : "none";
    }

    /// <summary>The full allowlist path, or <c>null</c> when no hash allowlist was configured.</summary>
    public string? AllowlistPath { get; }

    /// <summary>The normalized certificate thumbprints a signer must match.</summary>
    public IReadOnlyList<string> SignerThumbprints => _signers;

    /// <summary>Whether any check applies. A disabled policy leaves loading unchanged.</summary>
    public bool Enabled => AllowlistPath is not null || _signers.Count > 0;

    /// <summary>What the diagnostics surface reports about this policy.</summary>
    public PluginTrustDescription Describe() => new(_mode, AllowlistPath, _signers.Count, Enabled);

    /// <summary>
    /// Builds the policy from host options. The allowlist path is workspace-checked and must exist; a configured
    /// signer is refused on platforms without Authenticode trust verification.
    /// </summary>
    /// <exception cref="InvalidOperationException">The allowlist escapes the workspace.</exception>
    /// <exception cref="FileNotFoundException">The allowlist does not exist.</exception>
    /// <exception cref="InvalidDataException">The allowlist has a malformed line.</exception>
    public static PluginTrustPolicy Create(
        string? allowlistPath, IReadOnlyList<string> signers, string? workspace)
    {
        WorkspaceRule.Ensure(workspace, allowlistPath, "Plugin allowlist");

        var full = string.IsNullOrWhiteSpace(allowlistPath) ? null : Path.GetFullPath(allowlistPath);
        if (full is not null && !File.Exists(full))
            throw new FileNotFoundException(
                $"The plugin allowlist was not found: {full}. Create it with `sha256sum lib/*.dll` " +
                "(or `Get-FileHash -Algorithm SHA256 lib\\*.dll`) or omit --plugin-allowlist.",
                full);

        var normalized = signers
            .Select(NormalizeThumbprint)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalized.Length > 0 && !OperatingSystem.IsWindows())
            throw new InvalidOperationException(
                "--plugin-signer requires Windows Authenticode trust verification, which is not available on this " +
                "platform. Use --plugin-allowlist with SHA-256 hashes instead.");

        var hashes = full is null ? [] : ParseAllowlistFile(full);
        return new PluginTrustPolicy(full, hashes, normalized);
    }

    /// <summary>Refuses the file when it is not trusted. Every reason is collected before throwing.</summary>
    /// <exception cref="PluginTrustException">The file failed the configured checks.</exception>
    public void Enforce(string path)
    {
        if (!Enabled) return;

        var full = Path.GetFullPath(path);
        var hash = ComputeSha256(full);
        var reasons = new List<string>();

        if (AllowlistPath is not null && !_hashes.Contains(hash))
        {
            reasons.Add($"sha256 {hash} is not listed in the allowlist '{AllowlistPath}'");
        }

        if (_signers.Count > 0)
        {
            var signature = AuthenticodeVerifier.Verify(full);
            if (!signature.Verified)
            {
                reasons.Add($"Authenticode verification failed: {signature.Error}");
            }
            else if (!SignerMatches(signature))
            {
                reasons.Add(
                    $"the signer certificate thumbprint '{signature.Thumbprint}' does not match any --plugin-signer");
            }
        }

        if (reasons.Count == 0) return;

        var allowlistHint = AllowlistPath is null
            ? "No hash allowlist is configured; only signed and allowlisted-signer files are accepted."
            : $"Add a line starting with this hash to '{AllowlistPath}'.";

        throw new PluginTrustException(
            $"Plugin trust refused '{full}' (sha256 {hash}): {string.Join("; ", reasons)}. " +
            $"{allowlistHint} Omit --plugin-allowlist and --plugin-signer only when every plugin path you load " +
            "is trusted by other means.");
    }

    // 读取 SHA-256 清单：空行与 # 注释跳过；每行以 64 位十六进制哈希开头，其后是标签或文件名。
    // 这样 sha256sum 与 Get-FileHash 的默认输出都能直接用；重复哈希无害。
    internal static HashSet<string> ParseAllowlistFile(string path)
    {
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) continue;

            // Get-FileHash prints a header and a dashed rule above its rows; skip both.
            if (tokens.All(token => token.All(character => character is '-' or '='))) continue;
            if (string.Equals(tokens[0], "Algorithm", StringComparison.OrdinalIgnoreCase)) continue;

            string? hash = null;
            if (IsSha256(tokens[0]))
            {
                hash = tokens[0];
            }
            else if (tokens.Length > 1 && string.Equals(tokens[0], "SHA256", StringComparison.OrdinalIgnoreCase)
                     && IsSha256(tokens[1]))
            {
                hash = tokens[1];
            }

            if (hash is null)
            {
                throw new InvalidDataException(
                    $"The plugin allowlist '{path}' has a malformed line {lineNumber}: '{line}'. " +
                    "Every line must start with a 64-hex SHA-256, optionally followed by a label " +
                    "(sha256sum and Get-FileHash output are accepted); use # for comments.");
            }

            hashes.Add(hash.ToUpperInvariant());
        }

        return hashes;
    }

    // 去空白、冒号与连字符后统一成大写十六进制；证书属性页显示的 40 位与 SHA-256 的 64 位都接受。
    internal static string NormalizeThumbprint(string value)
    {
        var cleaned = new string(value
            .Where(character => !char.IsWhiteSpace(character) && character is not (':' or '-'))
            .ToArray())
            .ToUpperInvariant();

        if (cleaned.Length is not (40 or 64) || !cleaned.All(Uri.IsHexDigit))
        {
            throw new CliUsageException(
                $"--plugin-signer expects an X.509 certificate thumbprint (40 or 64 hex characters), got '{value}'.");
        }

        return cleaned;
    }

    private bool SignerMatches(AuthenticodeResult signature)
        => _signers.Contains(signature.Thumbprint ?? string.Empty, StringComparer.OrdinalIgnoreCase)
           || _signers.Contains(signature.Sha256Thumbprint ?? string.Empty, StringComparer.OrdinalIgnoreCase);

    private static bool IsSha256(string token) => token.Length == 64 && token.All(Uri.IsHexDigit);

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

// 插件文件没有通过宿主信任检查。
internal sealed class PluginTrustException(string message) : Exception(message);

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace VeloxDev.Cli;

// 工具作用域：read 只读、write 图编辑与任务写入、execute 执行节点、admin 任务管理写操作。
internal static class ToolScopes
{
    public const string Read = "read";
    public const string Write = "write";
    public const string Execute = "execute";
    public const string Admin = "admin";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Read, Write, Execute, Admin,
    };

    public static IReadOnlySet<string> ParseList(string? text, bool emptyMeansAll = false)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!All.Contains(part))
                throw new CliUsageException(
                    $"Unknown tool scope '{part}'. Expected {Read}, {Write}, {Execute} or {Admin}.");
            result.Add(part.ToLowerInvariant());
        }

        if (result.Count == 0 && emptyMeansAll)
            foreach (var scope in All) result.Add(scope);
        return result;
    }

    public static IReadOnlySet<string> Parse(IEnumerable<string> values)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (!All.Contains(value))
                throw new CliUsageException(
                    $"Unknown tool scope '{value}'. Expected {Read}, {Write}, {Execute} or {Admin}.");
            result.Add(value.ToLowerInvariant());
        }

        return result;
    }
}

// 一次请求的身份；stdio 与离线 CLI 使用拥有全部作用域的 local 主体。
internal sealed record CliPrincipal(
    string Subject,
    string AuthMethod,
    IReadOnlySet<string> Scopes)
{
    public static CliPrincipal Local { get; } = new(
        "local", "stdio", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ToolScopes.Read, ToolScopes.Write, ToolScopes.Execute, ToolScopes.Admin });

    public bool HasScope(string scope) => Scopes.Contains(scope);

    public string ScopesText => string.Join(',', Scopes.OrderBy(scope => scope, StringComparer.Ordinal));
}

// 当前异步流里的身份；HTTP 中间件写入，工具包装读取。
internal static class CliPrincipalContext
{
    private static readonly AsyncLocal<CliPrincipal?> Value = new();

    public static CliPrincipal? Current
    {
        get => Value.Value;
        set => Value.Value = value;
    }

    public static CliPrincipal Effective => Value.Value ?? CliPrincipal.Local;
}

// 作用域与任务属主校验的共享实现。
internal static class TaskAccess
{
    public static string Denied(string message)
        => JsonSerializer.Serialize(new { status = "denied", message },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

    public static string RequiredScope(bool readOnly, bool openWorld)
        => readOnly ? ToolScopes.Read : openWorld ? ToolScopes.Execute : ToolScopes.Write;

    public static string? CheckScope(CliPrincipal principal, string scope, string tool)
        => principal.HasScope(scope)
            ? null
            : $"Principal '{principal.Subject}' lacks required scope '{scope}' for tool '{tool}'.";

    // 未写属主的旧任务是工作区公共资源；新任务只对创建者与 admin 可见。
    public static string? CheckTaskOwner(VeloxDev.Cli.Tasks.TaskStore store, CliPrincipal principal, string? taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId)) return null;
        VeloxDev.Cli.Tasks.TaskMetadata metadata;
        try { metadata = store.Read(taskId); }
        catch (VeloxDev.Cli.Tasks.TaskStoreException) { return null; }
        if (string.IsNullOrEmpty(metadata.Owner)
            || string.Equals(metadata.Owner, principal.Subject, StringComparison.Ordinal)
            || principal.HasScope(ToolScopes.Admin))
            return null;
        return $"Principal '{principal.Subject}' cannot access task '{metadata.Id}'.";
    }
}

// 凭据 JSON 里的一条静态令牌。
internal sealed record TokenCredentialEntry(
    string Id,
    string Token,
    string Subject,
    IReadOnlySet<string> Scopes,
    DateTimeOffset? ExpiresAt);

// 凭据 JSON 里的一条客户端证书映射。
internal sealed record ClientCertificateEntry(
    string Sha256,
    string Subject,
    IReadOnlySet<string> Scopes);

// 受信任代理：单 IP 或 CIDR；X-Forwarded-* 只在这些对端发来时采信。
internal sealed class TrustedProxySet
{
    private readonly List<(IPAddress Address, int Prefix)> _entries;

    private TrustedProxySet(List<(IPAddress, int)> entries) => _entries = entries;

    public static TrustedProxySet Empty { get; } = new([]);

    public bool IsEmpty => _entries.Count == 0;

    public static TrustedProxySet Parse(IEnumerable<string> values)
    {
        var entries = new List<(IPAddress, int)>();
        foreach (var raw in values)
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0)
                throw new CliUsageException("--http-trusted-proxy requires an IP address or CIDR.");
            var slash = text.IndexOf('/');
            var addressText = slash < 0 ? text : text[..slash];
            if (!IPAddress.TryParse(addressText, out var address))
                throw new CliUsageException($"--http-trusted-proxy '{text}' is not an IP address or CIDR.");
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

            var maxPrefix = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            var prefix = maxPrefix;
            if (slash >= 0)
            {
                if (!int.TryParse(text[(slash + 1)..], out prefix) || prefix is < 0 || prefix > maxPrefix)
                    throw new CliUsageException($"--http-trusted-proxy '{text}' has an invalid prefix length.");
            }

            entries.Add((address, prefix));
        }

        return new TrustedProxySet(entries);
    }

    public bool IsTrusted(IPAddress? address)
    {
        if (address is null || _entries.Count == 0) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        foreach (var (candidate, prefix) in _entries)
        {
            if (candidate.AddressFamily != address.AddressFamily) continue;
            var left = candidate.GetAddressBytes();
            var right = address.GetAddressBytes();
            if (Matches(left, right, prefix)) return true;
        }

        return false;
    }

    // 从右往左跳过受信任代理，取第一个不受信任的 X-Forwarded-For 地址。
    public IPAddress ResolveClientIp(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null) return IPAddress.None;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (!IsTrusted(remote)) return remote;

        var header = context.Request.Headers["X-Forwarded-For"].ToString();
        if (string.IsNullOrWhiteSpace(header)) return remote;
        var hops = header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            if (!IPAddress.TryParse(hops[i], out var parsed)) break;
            if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
            if (!IsTrusted(parsed)) return parsed;
            remote = parsed;
        }

        return remote;
    }

    // 受信任代理声明 TLS 终止时，转发协议才算安全连接。
    public bool IsSecure(HttpContext context)
    {
        if (context.Request.IsHttps) return true;
        if (!IsTrusted(context.Connection.RemoteIpAddress)) return false;
        var proto = context.Request.Headers["X-Forwarded-Proto"].ToString();
        if (string.IsNullOrWhiteSpace(proto)) return false;
        var first = proto.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return first.Length > 0 && string.Equals(first[0], "https", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Matches(byte[] left, byte[] right, int prefix)
    {
        var fullBytes = prefix / 8;
        for (var i = 0; i < fullBytes; i++)
            if (left[i] != right[i]) return false;
        var remainingBits = prefix % 8;
        if (remainingBits == 0) return true;
        var mask = (byte)(0xFF << (8 - remainingBits));
        return (left[fullBytes] & mask) == (right[fullBytes] & mask);
    }
}

// 按客户端 IP 统计认证失败，达到阈值后在窗口内直接拒绝，阻断在线爆破。
internal sealed class AuthFailureLimiter
{
    private readonly int _maxFailures;
    private readonly TimeSpan _window;
    private readonly Dictionary<string, List<DateTimeOffset>> _failures = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public AuthFailureLimiter(int maxFailures, TimeSpan window)
    {
        _maxFailures = Math.Max(1, maxFailures);
        _window = window < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : window;
    }

    public bool IsBlocked(string key, out TimeSpan retryAfter)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (!_failures.TryGetValue(key, out var list))
            {
                retryAfter = TimeSpan.Zero;
                return false;
            }

            list.RemoveAll(time => now - time >= _window);
            if (list.Count == 0)
            {
                _failures.Remove(key);
                retryAfter = TimeSpan.Zero;
                return false;
            }

            if (list.Count < _maxFailures)
            {
                retryAfter = TimeSpan.Zero;
                return false;
            }

            retryAfter = list[0] + _window - now;
            if (retryAfter < TimeSpan.Zero) retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    public void Record(string key)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (!_failures.TryGetValue(key, out var list))
            {
                list = [];
                _failures[key] = list;
            }

            list.Add(now);
            list.RemoveAll(time => now - time >= _window);
            if (_failures.Count > 10_000) _failures.Clear();
        }
    }

    public void Reset(string key)
    {
        lock (_gate) _failures.Remove(key);
    }
}

// 凭据文件与令牌文件的静态读取规则。
internal static class SecretFiles
{
    public static string? ReadFirstNonEmptyLine(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }

        return null;
    }

    // Unix 下拒绝组/其他用户可读的密钥文件；Windows ACL 由部署平台负责。
    public static void EnsurePrivate(string path, bool strict, string label)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            var mode = File.GetUnixFileMode(path);
            const UnixFileMode exposed = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((mode & exposed) == 0) return;
            var message = $"{label} '{path}' is accessible to other users (mode {Convert.ToString((int)mode, 8)}); use chmod 600.";
            if (strict) throw new CliUsageException(message);
            CliLog.Warn("secret.permissions", message);
        }
        catch (IOException) { /* stat failure surfaces when the file is read */ }
        catch (UnauthorizedAccessException) { }
    }

    public static bool FixedTimeEquals(string presented, byte[] expectedHash)
    {
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        return CryptographicOperations.FixedTimeEquals(actual, expectedHash);
    }

    public static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}

// 凭据文件模型：tokens[] + clientCertificates[]；缺省作用域为全部四种。
internal sealed class CredentialFile
{
    public List<TokenCredentialEntry> Tokens { get; } = [];
    public List<ClientCertificateEntry> ClientCertificates { get; } = [];

    public static CredentialFile Parse(string json, string path, bool strict)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new CliUsageException($"Credentials file '{path}' is not valid JSON: {ex.Message}"); }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new CliUsageException($"Credentials file '{path}' must be a JSON object.");

            var result = new CredentialFile();
            if (root.TryGetProperty("tokens", out var tokens) && tokens.ValueKind != JsonValueKind.Null)
            {
                if (tokens.ValueKind != JsonValueKind.Array)
                    throw new CliUsageException($"Credentials file '{path}': 'tokens' must be an array.");
                var index = 0;
                foreach (var item in tokens.EnumerateArray())
                {
                    index++;
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new CliUsageException($"Credentials file '{path}': token entry #{index} must be an object.");
                    var token = ReadString(item, "token")
                        ?? throw new CliUsageException($"Credentials file '{path}': token entry #{index} needs a non-empty 'token'.");
                    if (strict && token.Length < 16)
                        throw new CliUsageException($"Credentials file '{path}': token entry #{index} is shorter than 16 characters.");
                    var id = ReadString(item, "id") ?? $"token-{index}";
                    var subject = ReadString(item, "subject") ?? id;
                    var scopes = ReadScopes(item, "scopes", strict, path, $"token entry '{id}'");
                    DateTimeOffset? expiresAt = null;
                    if (item.TryGetProperty("expiresAt", out var exp) && exp.ValueKind != JsonValueKind.Null)
                    {
                        if (exp.ValueKind != JsonValueKind.String || !DateTimeOffset.TryParse(exp.GetString(), out var parsed))
                            throw new CliUsageException($"Credentials file '{path}': token entry '{id}' has an invalid 'expiresAt'.");
                        expiresAt = parsed;
                    }

                    result.Tokens.Add(new TokenCredentialEntry(id, token, subject, scopes, expiresAt));
                }
            }

            if (root.TryGetProperty("clientCertificates", out var certs) && certs.ValueKind != JsonValueKind.Null)
            {
                if (certs.ValueKind != JsonValueKind.Array)
                    throw new CliUsageException($"Credentials file '{path}': 'clientCertificates' must be an array.");
                var index = 0;
                foreach (var item in certs.EnumerateArray())
                {
                    index++;
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new CliUsageException($"Credentials file '{path}': client certificate entry #{index} must be an object.");
                    var thumbprint = NormalizeThumbprint(ReadString(item, "sha256")
                        ?? throw new CliUsageException($"Credentials file '{path}': client certificate entry #{index} needs 'sha256'."));
                    var subject = ReadString(item, "subject") ?? $"cert:{thumbprint[..16]}";
                    var scopes = ReadScopes(item, "scopes", strict, path, $"client certificate '{subject}'");
                    result.ClientCertificates.Add(new ClientCertificateEntry(thumbprint, subject, scopes));
                }
            }

            return result;
        }
    }

    public static string NormalizeThumbprint(string raw)
    {
        var cleaned = raw.Trim().Replace(":", "").Replace(" ", "").Replace("-", "");
        if (cleaned.Length != 64 || !cleaned.All(Uri.IsHexDigit))
            throw new CliUsageException($"'{raw}' is not a SHA-256 certificate thumbprint (64 hex characters).");
        return cleaned.ToLowerInvariant();
    }

    private static string? ReadString(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
        return null;
    }

    private static IReadOnlySet<string> ReadScopes(JsonElement element, string name, bool strict, string path, string label)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind == JsonValueKind.Null) break;
            if (property.Value.ValueKind == JsonValueKind.String)
                return ToolScopes.ParseList(property.Value.GetString(), emptyMeansAll: true);
            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                var values = new List<string>();
                foreach (var item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                        throw new CliUsageException($"Credentials file '{path}': {label} has a non-string scope.");
                    values.Add(item.GetString()!);
                }

                var parsed = ToolScopes.Parse(values);
                if (parsed.Count == 0)
                    throw new CliUsageException($"Credentials file '{path}': {label} has an empty scope list.");
                return parsed;
            }

            throw new CliUsageException($"Credentials file '{path}': {label} 'scopes' must be a string or array.");
        }

        return new HashSet<string>(ToolScopes.All, StringComparer.OrdinalIgnoreCase);
    }
}

// OIDC/JWT 校验：JWKS 拉取、kid 轮换、issuer/audience/exp 校验与作用域提取。
internal sealed class JwtAuthenticator : IDisposable
{
    private static readonly string[] AllowedAlgorithms =
    [
        "RS256", "RS384", "RS512",
        "PS256", "PS384", "PS512",
        "ES256", "ES384", "ES512",
    ];

    private readonly string _issuer;
    private readonly string _audience;
    private readonly string? _jwksOverride;
    private readonly string _scopePrefix;
    private readonly HttpClient _http;
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly object _gate = new();
    private IReadOnlyList<SecurityKey> _keys = [];
    private string? _jwksUri;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private bool _disposed;

    private JwtAuthenticator(string issuer, string audience, string? jwksOverride, string scopePrefix, HttpClient http)
    {
        _issuer = issuer;
        _audience = audience;
        _jwksOverride = jwksOverride;
        _scopePrefix = scopePrefix;
        _http = http;
    }

    public string Issuer => _issuer;

    public string Audience => _audience;

    public static async Task<JwtAuthenticator> CreateAsync(CliOptions options, CancellationToken cancellationToken)
    {
        var issuer = options.OidcIssuer!;
        var audience = options.OidcAudience!;
        var jwks = options.OidcJwks;
        ValidateSecureUri(issuer, "OIDC issuer");
        if (jwks is not null) ValidateSecureUri(jwks, "OIDC JWKS");

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var authenticator = new JwtAuthenticator(
            issuer.TrimEnd('/'), audience, jwks, options.OidcScopePrefix ?? "veloxdev:", http);
        try
        {
            await authenticator.RefreshAsync(force: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not CliUsageException)
        {
            http.Dispose();
            throw new CliUsageException($"OIDC metadata could not be loaded: {ex.Message}");
        }
        catch
        {
            http.Dispose();
            throw;
        }

        return authenticator;
    }

    public static void ValidateSecureUri(string value, string label)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new CliUsageException($"{label} '{value}' must be an absolute http(s) URL.");
        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopback(uri))
            throw new CliUsageException($"{label} '{value}' must use HTTPS (http is accepted only for loopback).");
    }

    private static bool IsLoopback(Uri uri)
        => uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);

    public static bool LooksLikeJwt(string token) => token.Count(character => character == '.') == 2;

    public async Task<(CliPrincipal? Principal, string Reason)> ValidateAsync(string token)
    {
        var keys = CurrentKeys();
        var result = await ValidateWithKeysAsync(token, keys).ConfigureAwait(false);
        if (result is { IsValid: true })
        {
            var principal = ToPrincipal(result.ClaimsIdentity);
            return principal is null
                ? (null, "jwt_subject_missing")
                : (principal, "");
        }

        // 仅当令牌的 kid 不在当前密钥集里才刷新 JWKS，避免错令牌触发反复拉取。
        if (NeedsKeyRefresh(token, keys))
        {
            try
            {
                await RefreshAsync(force: false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                CliLog.Warn("oidc.refresh-failed", ex.Message);
            }

            result = await ValidateWithKeysAsync(token, CurrentKeys()).ConfigureAwait(false);
            if (result is { IsValid: true })
            {
                var principal = ToPrincipal(result.ClaimsIdentity);
                return principal is null
                    ? (null, "jwt_subject_missing")
                    : (principal, "");
            }
        }

        return (null, result?.Exception?.Message ?? "invalid_token");
    }

    private async Task<TokenValidationResult?> ValidateWithKeysAsync(string token, IReadOnlyList<SecurityKey> keys)
    {
        if (keys.Count == 0) return new TokenValidationResult { Exception = new SecurityTokenSignatureKeyNotFoundException("no signing keys") };
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = _issuer,
            ValidateAudience = true,
            ValidAudience = _audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,
            ValidAlgorithms = AllowedAlgorithms,
        };

        try
        {
            return await _handler.ValidateTokenAsync(token, parameters).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new TokenValidationResult { Exception = ex };
        }
    }

    private CliPrincipal? ToPrincipal(System.Security.Claims.ClaimsIdentity identity)
    {
        var subject = identity.FindFirst("sub")?.Value
            ?? identity.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject)) return null;

        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var claim in identity.FindAll("scope").Concat(identity.FindAll("scp")))
        {
            foreach (var raw in claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var candidate = raw.StartsWith(_scopePrefix, StringComparison.Ordinal)
                    ? raw[_scopePrefix.Length..]
                    : raw;
                if (ToolScopes.All.Contains(candidate)) scopes.Add(candidate.ToLowerInvariant());
            }
        }

        return new CliPrincipal(subject, "oidc", scopes);
    }

    private IReadOnlyList<SecurityKey> CurrentKeys()
    {
        lock (_gate) return _keys;
    }

    private bool NeedsKeyRefresh(string token, IReadOnlyList<SecurityKey> keys)
    {
        lock (_gate)
        {
            if (DateTimeOffset.UtcNow - _lastRefresh < TimeSpan.FromSeconds(1)) return false;
        }

        var kid = ReadKid(token);
        if (kid is null) return keys.Count == 0;
        return !keys.Any(key => string.Equals(key.KeyId, kid, StringComparison.Ordinal));
    }

    private static string? ReadKid(string token)
    {
        try
        {
            var firstDot = token.IndexOf('.');
            if (firstDot <= 0) return null;
            var header = Base64UrlEncoder.Decode(token[..firstDot]);
            using var document = JsonDocument.Parse(header);
            return document.RootElement.TryGetProperty("kid", out var kid) && kid.ValueKind == JsonValueKind.String
                ? kid.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task RefreshAsync(bool force, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!force && DateTimeOffset.UtcNow - _lastRefresh < TimeSpan.FromSeconds(1))
                return;
        }

        var uri = await ResolveJwksUriAsync(cancellationToken).ConfigureAwait(false);
        var json = await _http.GetStringAsync(uri, cancellationToken).ConfigureAwait(false);
        var set = new JsonWebKeySet(json);
        var keys = set.GetSigningKeys().Where(key => key is not null).ToArray();
        if (keys.Length == 0)
            throw new CliUsageException($"OIDC JWKS from {uri} contains no signing keys.");
        lock (_gate)
        {
            _keys = keys;
            _lastRefresh = DateTimeOffset.UtcNow;
            _jwksUri = uri;
        }
    }

    private async Task<string> ResolveJwksUriAsync(CancellationToken cancellationToken)
    {
        if (_jwksOverride is not null) return _jwksOverride;
        string? cached;
        lock (_gate) cached = _jwksUri;
        if (cached is not null && !_jwksUri!.EndsWith("/.well-known/jwks.json", StringComparison.Ordinal)) return cached;

        var discoveryUrl = _issuer + "/.well-known/openid-configuration";
        var json = await _http.GetStringAsync(discoveryUrl, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("jwks_uri", out var property) || property.ValueKind != JsonValueKind.String)
            throw new CliUsageException($"OIDC discovery document at {discoveryUrl} has no 'jwks_uri'.");
        var uri = property.GetString()!;
        ValidateSecureUri(uri, "OIDC jwks_uri");
        return uri;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}

// 认证结果的来源：静态令牌文件（可热更新）、凭据 JSON、环境变量、命令行、OIDC、mTLS。
internal sealed class CredentialStore : IDisposable
{
    private readonly CliOptions _options;
    private readonly string? _tokenFile;
    private readonly string? _credentialsFile;
    private readonly string? _fixedToken;
    private readonly string _legacySubject;
    private readonly bool _strict;
    private readonly JwtAuthenticator? _oidc;
    private readonly List<(TokenCredentialEntry Entry, byte[] Hash)> _fixedTokens = [];
    private readonly Dictionary<string, ClientCertificateEntry> _fixedClientCerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlySet<string> _defaultClientScopes;
    private readonly string _defaultClientSubjectPrefix = "cert:";
    private readonly X509Certificate2? _clientCa;
    private readonly bool _requireClientCertificate;
    private readonly object _gate = new();
    private string _tokenFileText = "";
    private string _tokenFileValue = "";
    private string _credentialsFileText = "";
    private CredentialFile? _fileCredentials;

    private CredentialStore(
        CliOptions options,
        string? tokenFile,
        string? credentialsFile,
        string? fixedToken,
        JwtAuthenticator? oidc,
        X509Certificate2? clientCa,
        IReadOnlySet<string> defaultClientScopes,
        CredentialFile initialFileCredentials)
    {
        _options = options;
        _tokenFile = tokenFile;
        _credentialsFile = credentialsFile;
        _fixedToken = fixedToken;
        _legacySubject = string.IsNullOrWhiteSpace(options.HttpTokenSubject) ? "default" : options.HttpTokenSubject!;
        _strict = options.StrictSecurity;
        _oidc = oidc;
        _clientCa = clientCa;
        _defaultClientScopes = defaultClientScopes;
        _fileCredentials = initialFileCredentials;

        if (!string.IsNullOrEmpty(fixedToken) && tokenFile is null)
            _fixedTokens.Add((new TokenCredentialEntry(_legacySubject, fixedToken, _legacySubject, ToolScopes.All, null), SecretFiles.Hash(fixedToken)));

        foreach (var thumbprint in options.HttpClientCertThumbprints)
        {
            var normalized = CredentialFile.NormalizeThumbprint(thumbprint);
            _fixedClientCerts[normalized] = new ClientCertificateEntry(
                normalized, $"cert:{normalized[..16]}", defaultClientScopes);
        }

        _requireClientCertificate = clientCa is not null
            || options.HttpClientCertThumbprints.Count > 0
            || initialFileCredentials.ClientCertificates.Count > 0;
    }

    public bool RequiresClientCertificate => _requireClientCertificate;

    public bool OidcEnabled => _oidc is not null;

    public static async Task<CredentialStore> CreateAsync(CliOptions options, CancellationToken cancellationToken)
    {
        JwtAuthenticator? oidc = null;
        if (!string.IsNullOrWhiteSpace(options.OidcIssuer))
            oidc = await JwtAuthenticator.CreateAsync(options, cancellationToken).ConfigureAwait(false);

        X509Certificate2? ca = null;
        if (!string.IsNullOrWhiteSpace(options.HttpClientCa))
        {
            var path = Path.GetFullPath(options.HttpClientCa);
            if (!File.Exists(path))
                throw new CliUsageException($"--http-client-ca was not found: {path}");
            try { ca = X509Certificate2.CreateFromPem(File.ReadAllText(path)); }
            catch (Exception ex) { throw new CliUsageException($"--http-client-ca could not be loaded: {ex.Message}"); }
        }

        CredentialFile fileCredentials = new();
        if (!string.IsNullOrWhiteSpace(options.HttpCredentialsFile))
        {
            var path = Path.GetFullPath(options.HttpCredentialsFile);
            if (!File.Exists(path))
                throw new CliUsageException($"--http-credentials-file was not found: {path}");
            SecretFiles.EnsurePrivate(path, options.StrictSecurity, "Credentials file");
            fileCredentials = CredentialFile.Parse(File.ReadAllText(path), path, options.StrictSecurity);
        }

        if (!string.IsNullOrWhiteSpace(options.HttpTokenFile))
            SecretFiles.EnsurePrivate(Path.GetFullPath(options.HttpTokenFile), options.StrictSecurity, "Token file");

        if (options.StrictSecurity && !string.IsNullOrWhiteSpace(options.HttpToken) && options.HttpTokenSource is HttpTokenSource.File or HttpTokenSource.Environment)
        {
            if (options.HttpToken.Length < 16)
                throw new CliUsageException("--strict-security requires a bearer token of at least 16 characters.");
        }

        var defaultClientScopes = ToolScopes.ParseList(options.HttpClientScopes, emptyMeansAll: true);
        var store = new CredentialStore(
            options, options.HttpTokenFile, options.HttpCredentialsFile,
            options.HttpTokenSource is HttpTokenSource.File ? null : options.HttpToken,
            oidc, ca, defaultClientScopes, fileCredentials);
        return store;
    }

    public CliPrincipal? Authenticate(HttpContext context, out string reason)
    {
        reason = "";
        var header = context.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(header))
            return AuthenticateBearer(header, out reason);

        if (context.Connection.ClientCertificate is { } certificate && _requireClientCertificate)
        {
            var principal = PrincipalFromCertificate(certificate);
            if (principal is not null) return principal;
            reason = "client_certificate_not_allowed";
            return null;
        }

        reason = "missing_credentials";
        return null;
    }

    private CliPrincipal? AuthenticateBearer(string header, out string reason)
    {
        reason = "";
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            reason = "invalid_authorization_scheme";
            return null;
        }

        var token = header["Bearer ".Length..].Trim();
        if (token.Length == 0)
        {
            reason = "missing_token";
            return null;
        }

        var credentialFile = ReloadCredentialsFile();
        var presentedHash = SecretFiles.Hash(token);

        foreach (var (entry, hash) in _fixedTokens)
        {
            if (!CryptographicOperations.FixedTimeEquals(presentedHash, hash)) continue;
            if (IsExpired(entry))
            {
                reason = "token_expired";
                return null;
            }

            return new CliPrincipal(entry.Subject, "token", entry.Scopes);
        }

        var tokenFile = ReloadTokenFile();
        if (!string.IsNullOrEmpty(tokenFile)
            && CryptographicOperations.FixedTimeEquals(presentedHash, SecretFiles.Hash(tokenFile)))
        {
            return new CliPrincipal(_legacySubject, "token", ToolScopes.All);
        }

        if (credentialFile is not null)
        {
            foreach (var entry in credentialFile.Tokens)
            {
                if (!SecretFiles.FixedTimeEquals(token, SecretFiles.Hash(entry.Token))) continue;
                if (IsExpired(entry))
                {
                    reason = "token_expired";
                    return null;
                }

                return new CliPrincipal(entry.Subject, "token", entry.Scopes);
            }
        }

        if (_oidc is not null && JwtAuthenticator.LooksLikeJwt(token))
        {
            try
            {
                var (principal, jwtReason) = _oidc.ValidateAsync(token).GetAwaiter().GetResult();
                if (principal is not null) return principal;
                reason = jwtReason;
                return null;
            }
            catch (Exception ex)
            {
                reason = "oidc_validation_failed: " + ex.Message;
                return null;
            }
        }

        reason = "invalid_token";
        return null;
    }

    // Kestrel 握手回调：显式指纹列表或受信 CA 任一满足校验即接受。
    public bool ValidateClientCertificate(X509Certificate2 certificate, X509Chain? ignored, System.Net.Security.SslPolicyErrors errors)
    {
        var thumbprint = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
        var allowed = AllowedClientCertificate(thumbprint);
        var hasList = _fixedClientCerts.Count > 0 || ReloadCredentialsFile()?.ClientCertificates.Count > 0;
        if (hasList && allowed is null) return false;

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        if (_clientCa is not null)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(_clientCa);
        }

        return chain.Build(certificate);
    }

    private CliPrincipal? PrincipalFromCertificate(X509Certificate2 certificate)
    {
        var thumbprint = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
        var entry = AllowedClientCertificate(thumbprint);
        if (entry is not null)
            return new CliPrincipal(entry.Subject, "mtls", entry.Scopes);

        // 只配置了受信 CA、没有显式指纹时，证书主体即身份。
        if (_clientCa is not null && _fixedClientCerts.Count == 0 && ReloadCredentialsFile()?.ClientCertificates.Count is not > 0)
        {
            var name = certificate.GetNameInfo(X509NameType.SimpleName, false);
            var subject = string.IsNullOrWhiteSpace(name) ? _defaultClientSubjectPrefix + thumbprint[..16] : name;
            return new CliPrincipal(subject, "mtls", _defaultClientScopes);
        }

        return null;
    }

    private ClientCertificateEntry? AllowedClientCertificate(string thumbprint)
    {
        if (_fixedClientCerts.TryGetValue(thumbprint, out var fixedEntry)) return fixedEntry;
        var file = ReloadCredentialsFile();
        if (file is null) return null;
        foreach (var entry in file.ClientCertificates)
            if (string.Equals(entry.Sha256, thumbprint, StringComparison.OrdinalIgnoreCase))
                return entry;
        return null;
    }

    private bool IsExpired(TokenCredentialEntry entry)
        => entry.ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow;

    private string ReloadTokenFile()
    {
        if (_tokenFile is null) return "";
        var path = Path.GetFullPath(_tokenFile);
        try
        {
            var text = File.ReadAllText(path);
            if (text == _tokenFileText) return _tokenFileValue;
            try { SecretFiles.EnsurePrivate(path, _strict, "Token file"); }
            catch (CliUsageException ex)
            {
                CliLog.Error("token-file.permissions", ex.Message);
                return "";
            }

            var value = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.Length > 0) ?? "";
            _tokenFileText = text;
            _tokenFileValue = value;
            return value;
        }
        catch (Exception ex)
        {
            CliLog.Warn("token-file.read-failed", ex.Message);
            return "";
        }
    }

    private CredentialFile? ReloadCredentialsFile()
    {
        if (_credentialsFile is null) return _fileCredentials;
        var path = Path.GetFullPath(_credentialsFile);
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex)
        {
            CliLog.Warn("credentials-file.read-failed", ex.Message);
            return _fileCredentials;
        }

        lock (_gate)
        {
            if (text == _credentialsFileText) return _fileCredentials;
        }

        try
        {
            SecretFiles.EnsurePrivate(path, _strict, "Credentials file");
            var parsed = CredentialFile.Parse(text, path, _strict);
            lock (_gate)
            {
                _fileCredentials = parsed;
                _credentialsFileText = text;
            }

            return parsed;
        }
        catch (CliUsageException ex)
        {
            CliLog.Error("credentials-file.permissions", ex.Message);
            return _fileCredentials;
        }
        catch (Exception ex)
        {
            CliLog.Warn("credentials-file.reload-failed", ex.Message);
            return _fileCredentials;
        }
    }

    public void Dispose()
    {
        _oidc?.Dispose();
        _clientCa?.Dispose();
    }
}

// 只追加的审计记录：JSON Lines 文件为主存储，可选 OTLP/HTTP JSON 转发。
internal sealed class CliAudit : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path;
    private readonly string? _otlpEndpoint;
    private readonly HttpClient? _http;
    private readonly object _gate = new();
    private int _otlpWarned;

    public CliAudit(string path, string? otlpEndpoint)
    {
        _path = System.IO.Path.GetFullPath(path);
        _otlpEndpoint = string.IsNullOrWhiteSpace(otlpEndpoint) ? null : otlpEndpoint;
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (_otlpEndpoint is not null) _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    }

    public string Path => _path;

    public void ToolCall(
        CliPrincipal principal,
        string tool,
        string? taskId,
        string? requiredScope,
        bool ok,
        double durationMs,
        int resultChars,
        string? arguments,
        string? error)
    {
        Write(new Dictionary<string, object?>
        {
            ["event"] = "tool.call",
            ["at"] = DateTimeOffset.UtcNow,
            ["principal"] = principal.Subject,
            ["authMethod"] = principal.AuthMethod,
            ["tool"] = tool,
            ["taskId"] = taskId,
            ["scope"] = requiredScope,
            ["ok"] = ok,
            ["durationMs"] = Math.Round(durationMs, 3),
            ["resultChars"] = resultChars,
            ["arguments"] = Truncate(arguments, 400),
            ["error"] = Truncate(error, 400),
        });
    }

    public void AuthFailure(string reason, string remoteIp, string path, string method)
    {
        Write(new Dictionary<string, object?>
        {
            ["event"] = "auth.failure",
            ["at"] = DateTimeOffset.UtcNow,
            ["reason"] = reason,
            ["remoteIp"] = remoteIp,
            ["path"] = path,
            ["method"] = method,
        });
    }

    public void Write(IDictionary<string, object?> record)
    {
        var line = JsonSerializer.Serialize(record, Json);
        lock (_gate)
        {
            using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        if (_http is not null) ExportOtlp(record, line);
    }

    private void ExportOtlp(IDictionary<string, object?> record, string line)
    {
        try
        {
            var attributes = record
                .Where(pair => pair.Key is not ("at" or "arguments" or "error"))
                .Select(pair => new Dictionary<string, object?>
                {
                    ["key"] = pair.Key,
                    ["value"] = new Dictionary<string, object?> { ["stringValue"] = pair.Value?.ToString() ?? "" },
                })
                .ToArray();
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;
            var payload = new Dictionary<string, object?>
            {
                ["resourceLogs"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["resource"] = new Dictionary<string, object?>
                        {
                            ["attributes"] = new[]
                            {
                                new Dictionary<string, object?>
                                {
                                    ["key"] = "service.name",
                                    ["value"] = new Dictionary<string, object?> { ["stringValue"] = "veloxdev-cli" },
                                },
                            },
                        },
                        ["scopeLogs"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["scope"] = new Dictionary<string, object?> { ["name"] = "VeloxDev.Cli.Audit" },
                                ["logRecords"] = new[]
                                {
                                    new Dictionary<string, object?>
                                    {
                                        ["timeUnixNano"] = timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                        ["severityText"] = "INFO",
                                        ["body"] = new Dictionary<string, object?> { ["stringValue"] = line },
                                        ["attributes"] = attributes,
                                    },
                                },
                            },
                        },
                    },
                },
            };

            using var content = new StringContent(
                JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");
            using var response = _http!.Send(new HttpRequestMessage(HttpMethod.Post, _otlpEndpoint) { Content = content });
            if (!response.IsSuccessStatusCode && Interlocked.Exchange(ref _otlpWarned, 1) == 0)
                CliLog.Warn("audit.otlp-rejected", $"OTLP collector returned {(int)response.StatusCode}.");
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _otlpWarned, 1) == 0)
                CliLog.Warn("audit.otlp-failed", ex.Message);
        }
    }

    private static string? Truncate(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max];

    public void Dispose() => _http?.Dispose();
}

// 一次握手使用的叶证书与中间证书链快照；证书轮换时由 Kestrel 重建监听器。
internal sealed record CertificateBundle(
    X509Certificate2 Leaf,
    X509Certificate2Collection Chain,
    string Stamp);

// TLS 证书热加载：按文件时间戳检测替换，加载失败时保留上一份有效证书；同时携带 PEM/PFX 里的中间证书链。
internal sealed class ReloadingCertificateProvider
{
    private readonly string _certPath;
    private readonly string? _keyPath;
    private readonly string? _password;
    private readonly object _gate = new();
    private X509Certificate2 _current = null!;
    private readonly X509Certificate2Collection _chain = new();
    private string _stamp;

    public ReloadingCertificateProvider(CliOptions options)
    {
        _certPath = Path.GetFullPath(options.HttpCert ?? options.HttpCertPem!);
        _keyPath = options.HttpCertPem is not null ? Path.GetFullPath(options.HttpKeyPem!) : null;
        _password = options.HttpCertPassword;
        if (!File.Exists(_certPath))
            throw new FileNotFoundException($"The HTTP certificate was not found: {_certPath}", _certPath);
        if (_keyPath is not null && !File.Exists(_keyPath))
            throw new FileNotFoundException($"The HTTP certificate key was not found: {_keyPath}", _keyPath);
        _stamp = ComputeStamp();
        var (leaf, chain) = Load();
        _current = leaf;
        foreach (var certificate in chain) _chain.Add(certificate);
    }

    public X509Certificate2 Current
    {
        get
        {
            Refresh();
            lock (_gate) return _current;
        }
    }

    // Kestrel 每个握手读取同一集合实例；热加载时原地替换内容，中间证书随叶证书一起更新。
    public X509Certificate2Collection Chain
    {
        get
        {
            Refresh();
            return _chain;
        }
    }

    public CertificateBundle Snapshot()
    {
        Refresh();
        lock (_gate)
        {
            var chain = new X509Certificate2Collection();
            chain.AddRange(_chain);
            return new CertificateBundle(_current, chain, _stamp);
        }
    }

    // 轮询文件时间戳，检测到证书或密钥文件变化后返回；取消时静默结束。
    public async Task WaitForChangeAsync(string stamp, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                string current;
                try { current = ComputeStamp(); }
                catch { continue; }
                if (current != stamp) return;
            }
        }
        catch (OperationCanceledException)
        {
            // 监听器停止或测试结束。
        }
    }

    private void Refresh()
    {
        string stamp;
        try { stamp = ComputeStamp(); }
        catch { return; }
        lock (_gate)
        {
            if (stamp == _stamp) return;
            try
            {
                var (leaf, chain) = Load();
                _current = leaf;
                _chain.Clear();
                foreach (var certificate in chain) _chain.Add(certificate);
                _stamp = stamp;
                CliLog.Info("http.certificate-reloaded", "The HTTP server certificate was reloaded.");
            }
            catch (Exception ex)
            {
                CliLog.Warn("http.certificate-reload-failed", ex.Message);
            }
        }
    }

    private string ComputeStamp()
    {
        var certInfo = new FileInfo(_certPath);
        var keyInfo = _keyPath is null ? null : new FileInfo(_keyPath);
        return $"{certInfo.LastWriteTimeUtc.Ticks}:{certInfo.Length}:{keyInfo?.LastWriteTimeUtc.Ticks}:{keyInfo?.Length}";
    }

    private (X509Certificate2 Leaf, X509Certificate2Collection Chain) Load()
    {
        if (_keyPath is null)
        {
            var collection = X509CertificateLoader.LoadPkcs12CollectionFromFile(_certPath, _password);
            var leaf = collection.Cast<X509Certificate2>().FirstOrDefault(certificate => certificate.HasPrivateKey)
                ?? collection.Cast<X509Certificate2>().FirstOrDefault()
                ?? throw new InvalidDataException($"The PKCS#12 file '{_certPath}' contains no certificate.");
            var chain = IntermediateCertificates(collection, leaf);
            return (leaf, chain);
        }

        using var pemCertificate = X509Certificate2.CreateFromPemFile(_certPath, _keyPath);
        // Windows 的 Kestrel 不能直接使用 PEM 产生的临时私钥句柄，重新导入成 PKCS#12 才可用。
        var leafWithKey = X509CertificateLoader.LoadPkcs12(
            pemCertificate.Export(X509ContentType.Pkcs12), null);

        var all = ReadPemCertificates(_certPath);
        var chainFromPem = new X509Certificate2Collection();
        var leafThumbprint = leafWithKey.Thumbprint;
        foreach (var certificate in all)
        {
            if (string.Equals(certificate.Thumbprint, leafThumbprint, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsSelfSigned(certificate)) continue;
            if (chainFromPem.Cast<X509Certificate2>().Any(existing =>
                    string.Equals(existing.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)))
                continue;
            chainFromPem.Add(certificate);
        }

        return (leafWithKey, chainFromPem);
    }

    private static X509Certificate2Collection IntermediateCertificates(
        X509Certificate2Collection source, X509Certificate2 leaf)
    {
        var chain = new X509Certificate2Collection();
        foreach (var certificate in source.Cast<X509Certificate2>())
        {
            if (ReferenceEquals(certificate, leaf)) continue;
            if (string.Equals(certificate.Thumbprint, leaf.Thumbprint, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsSelfSigned(certificate)) continue;
            if (chain.Cast<X509Certificate2>().Any(existing =>
                    string.Equals(existing.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)))
                continue;
            chain.Add(certificate);
        }

        return chain;
    }

    private static List<X509Certificate2> ReadPemCertificates(string path)
    {
        var text = File.ReadAllText(path);
        var remaining = text.AsSpan();
        var certificates = new List<X509Certificate2>();
        while (PemEncoding.TryFind(remaining, out var fields))
        {
            var isCertificate = remaining[fields.Label].SequenceEqual("CERTIFICATE".AsSpan());
            var start = fields.Location.Start.GetOffset(remaining.Length);
            var end = fields.Location.End.GetOffset(remaining.Length);
            var block = remaining[start..end].ToString();
            remaining = remaining[end..];
            if (isCertificate)
                certificates.Add(X509Certificate2.CreateFromPem(block));
        }

        return certificates;
    }

    private static bool IsSelfSigned(X509Certificate2 certificate)
        => certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);
}

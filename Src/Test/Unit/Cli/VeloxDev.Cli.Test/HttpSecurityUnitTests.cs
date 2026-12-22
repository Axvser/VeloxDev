using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using VeloxDev.Cli.Tasks;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

/// <summary>Unit coverage for the HTTP security building blocks used by the cloud-facing modes.</summary>
[TestClass]
public class HttpSecurityUnitTests
{
    [TestMethod]
    public void NonLoopbackPlainHttpNeedsTlsOrTrustedProxy()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-host", "0.0.0.0", "--http-token", "secret-token",
        ]));

        var proxied = CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-host", "0.0.0.0", "--http-token", "secret-token",
            "--http-trusted-proxy", "10.0.0.0/8",
        ]);
        Assert.AreEqual(600, proxied.HttpRateLimit);
        Assert.AreEqual("1.2", proxied.HttpTlsMinVersion);

        var tls = CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-host", "0.0.0.0", "--http-token", "secret-token",
            "--http-cert", "server.pfx", "--http-tls-min-version", "1.3",
        ]);
        Assert.AreEqual("1.3", tls.HttpTlsMinVersion);
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-token", "secret-token", "--http-tls-min-version", "1.0",
        ]));
    }

    [TestMethod]
    public void StrictSecurityRejectsSecretsOnTheCommandLine()
    {
        var tokenFile = TestPaths.CreateFile("veloxdev", ".tmp");
        var passwordFile = TestPaths.CreateFile("veloxdev", ".tmp");
        try
        {
            File.WriteAllText(tokenFile, "long-enough-token-0123456789");
            File.WriteAllText(passwordFile, "pfx-password");
            Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
                "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-token-file", tokenFile,
                "--http-cert", "server.pfx", "--http-cert-password", "plain", "--strict-security",
            ]));

            var fromFile = CliOptions.Parse([
                "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-token-file", tokenFile,
                "--http-cert", "server.pfx", "--http-cert-password-file", passwordFile, "--strict-security",
            ]);
            Assert.AreEqual("pfx-password", fromFile.HttpCertPassword);

            // A declared trusted proxy is the explicit way to accept ingress TLS termination outside loopback.
            var proxied = CliOptions.Parse([
                "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--http-host", "0.0.0.0",
                "--http-token-file", tokenFile, "--http-trusted-proxy", "10.0.0.0/8", "--strict-security",
            ]);
            Assert.AreEqual(1, proxied.HttpTrustedProxies.Count);
        }
        finally
        {
            File.Delete(tokenFile);
            File.Delete(passwordFile);
        }
    }

    [TestMethod]
    public void OidcOptionsRequireIssuerAudienceAndHttpsOutsideLoopback()
    {
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--oidc-issuer", "https://idp.example.com",
        ]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--oidc-issuer", "http://idp.example.com",
            "--oidc-audience", "veloxdev",
        ]));
        var loopback = CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--oidc-issuer", "http://127.0.0.1:5000",
            "--oidc-audience", "veloxdev",
        ]);
        Assert.IsTrue(loopback.HasHttpAuthentication);
        Assert.AreEqual("veloxdev", loopback.OidcAudience);
    }

    [TestMethod]
    public void CredentialFileParsesScopedTokensAndCertificates()
    {
        var thumbprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cert"))).ToLowerInvariant();
        var json = $$"""
            {
              "tokens": [
                { "id": "ci", "token": "ci-token-0123456789", "subject": "svc-ci", "scopes": ["read", "write"], "expiresAt": "2030-01-01T00:00:00Z" }
              ],
              "clientCertificates": [
                { "sha256": "{{thumbprint}}", "subject": "team-a", "scopes": ["read", "execute"] }
              ]
            }
            """;
        var file = CredentialFile.Parse(json, "credentials.json", strict: true);
        Assert.AreEqual(1, file.Tokens.Count);
        Assert.AreEqual("svc-ci", file.Tokens[0].Subject);
        Assert.IsTrue(file.Tokens[0].Scopes.Contains("write"));
        Assert.IsFalse(file.Tokens[0].Scopes.Contains("admin"));
        Assert.IsNotNull(file.Tokens[0].ExpiresAt);
        Assert.AreEqual("team-a", file.ClientCertificates[0].Subject);

        Assert.ThrowsExactly<CliUsageException>(() => CredentialFile.Parse(
            """{ "tokens": [ { "token": "short", "scopes": ["read"] } ] }""", "credentials.json", strict: true));
        Assert.ThrowsExactly<CliUsageException>(() => CredentialFile.Parse(
            """{ "tokens": [ { "token": "0123456789abcdef", "scopes": ["root"] } ] }""", "credentials.json", strict: true));
        Assert.ThrowsExactly<CliUsageException>(() => CredentialFile.Parse(
            """{ "clientCertificates": [ { "sha256": "abc" } ] }""", "credentials.json", strict: true));
    }

    [TestMethod]
    public void TrustedProxyResolvesClientAddressAndSchemeOnlyFromTrustedPeers()
    {
        var proxies = TrustedProxySet.Parse(["10.0.0.0/8", "127.0.0.1"]);
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.1");
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        Assert.AreEqual("203.0.113.9", HttpHosting.ClientIp(context, proxies).ToString());
        Assert.IsTrue(HttpHosting.IsSecure(context, proxies));

        var untrustedContext = new DefaultHttpContext();
        untrustedContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.7");
        untrustedContext.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
        untrustedContext.Request.Headers["X-Forwarded-Proto"] = "https";
        Assert.AreEqual("198.51.100.7", HttpHosting.ClientIp(untrustedContext, proxies).ToString());
        Assert.IsFalse(HttpHosting.IsSecure(untrustedContext, proxies));

        Assert.ThrowsExactly<CliUsageException>(() => TrustedProxySet.Parse(["not-an-ip"]));
        Assert.ThrowsExactly<CliUsageException>(() => TrustedProxySet.Parse(["10.0.0.0/99"]));
    }

    [TestMethod]
    public void AuthFailureLimiterBlocksAfterTheWindowThresholdAndResets()
    {
        var limiter = new AuthFailureLimiter(maxFailures: 2, window: TimeSpan.FromMinutes(1));
        Assert.IsFalse(limiter.IsBlocked("127.0.0.1", out _));
        limiter.Record("127.0.0.1");
        Assert.IsFalse(limiter.IsBlocked("127.0.0.1", out _));
        limiter.Record("127.0.0.1");
        Assert.IsTrue(limiter.IsBlocked("127.0.0.1", out var retryAfter));
        Assert.IsTrue(retryAfter > TimeSpan.Zero);
        limiter.Reset("127.0.0.1");
        Assert.IsFalse(limiter.IsBlocked("127.0.0.1", out _));
    }

    [TestMethod]
    public async Task CredentialStoreEnforcesScopesExpiryAndHotReload()
    {
        using var workspace = new TempCliWorkspace();
        var credentialsPath = workspace.File("credentials.json");
        File.WriteAllText(credentialsPath, """
            {
              "tokens": [
                { "id": "alice", "token": "alice-token-0123456789", "subject": "alice", "scopes": ["read", "write"] },
                { "id": "old", "token": "expired-token-0123456789", "subject": "old", "scopes": ["read"], "expiresAt": "2020-01-01T00:00:00Z" }
              ]
            }
            """);
        var options = CliOptions.Parse([
            "mcp", "--workspace", workspace.Path, "--archive", "a.json", "--http", "--http-credentials-file", credentialsPath,
        ]);
        using var store = await CredentialStore.CreateAsync(options, CancellationToken.None);

        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer alice-token-0123456789";
        var principal = store.Authenticate(context, out var reason);
        Assert.IsNotNull(principal, reason);
        Assert.AreEqual("alice", principal!.Subject);
        CollectionAssert.AreEquivalent(new[] { "read", "write" }, principal.Scopes.ToArray());

        context.Request.Headers.Authorization = "Bearer expired-token-0123456789";
        Assert.IsNull(store.Authenticate(context, out reason));
        Assert.AreEqual("token_expired", reason);

        context.Request.Headers.Authorization = "Bearer nope";
        Assert.IsNull(store.Authenticate(context, out reason));
        Assert.AreEqual("invalid_token", reason);

        // 同一 subject 轮换令牌：无需重启，旧令牌立即失效。
        File.WriteAllText(credentialsPath, """
            {
              "tokens": [
                { "id": "alice", "token": "alice-rotated-token-9876543210", "subject": "alice", "scopes": ["read"] }
              ]
            }
            """);
        context.Request.Headers.Authorization = "Bearer alice-token-0123456789";
        Assert.IsNull(store.Authenticate(context, out _));
        context.Request.Headers.Authorization = "Bearer alice-rotated-token-9876543210";
        var rotated = store.Authenticate(context, out _);
        Assert.IsNotNull(rotated);
        Assert.IsTrue(rotated!.HasScope("read"));
        Assert.IsFalse(rotated.HasScope("write"));
    }

    [TestMethod]
    public async Task JwtAuthenticatorValidatesClaimsAlgorithmsAndRotatesKeys()
    {
        using var key1 = RSA.Create(2048);
        using var key2 = RSA.Create(2048);
        var jwks = JwksJson(("k1", key1));
        using var server = new LoopbackJsonServer((_, path) => path == "/jwks" ? jwks : null);
        var issuer = server.BaseUrl;
        var options = CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http",
            "--oidc-issuer", issuer, "--oidc-audience", "veloxdev", "--oidc-jwks", issuer + "/jwks",
        ]);
        using var authenticator = await JwtAuthenticator.CreateAsync(options, CancellationToken.None);

        var token = SignJwt(key1, "k1", issuer, "veloxdev", "alice", "veloxdev:read veloxdev:write");
        var (principal, reason) = await authenticator.ValidateAsync(token);
        Assert.IsNotNull(principal, reason);
        Assert.AreEqual("alice", principal!.Subject);
        Assert.AreEqual("oidc", principal.AuthMethod);
        CollectionAssert.AreEquivalent(new[] { "read", "write" }, principal.Scopes.ToArray());

        // 未加前缀的 scope 也接受。
        var rawScope = SignJwt(key1, "k1", issuer, "veloxdev", "bob", "read");
        var (bob, _) = await authenticator.ValidateAsync(rawScope);
        Assert.IsNotNull(bob);
        Assert.IsTrue(bob!.HasScope("read"));
        Assert.IsFalse(bob.HasScope("write"));

        var wrongAudience = SignJwt(key1, "k1", issuer, "someone-else", "alice", "read");
        Assert.IsNull((await authenticator.ValidateAsync(wrongAudience)).Principal);

        var expired = SignJwt(key1, "k1", issuer, "veloxdev", "alice", "read",
            expires: DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.IsNull((await authenticator.ValidateAsync(expired)).Principal);

        var none = UnsignedToken(issuer, "veloxdev", "alice");
        Assert.IsNull((await authenticator.ValidateAsync(none)).Principal);

        // 密钥轮换：JWKS 换到 k2 后，带 k2 的令牌触发一次刷新并验证成功。
        jwks = JwksJson(("k2", key2));
        await Task.Delay(1100);
        var token2 = SignJwt(key2, "k2", issuer, "veloxdev", "carol", "veloxdev:read");
        var (carol, rotationReason) = await authenticator.ValidateAsync(token2);
        Assert.IsNotNull(carol, rotationReason);
        Assert.AreEqual("carol", carol!.Subject);
    }

    [TestMethod]
    public void JwtAuthenticatorRejectsUnknownKeyAndBadSignature()
    {
        using var key1 = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var jwks = JwksJson(("k1", key1));
        using var server = new LoopbackJsonServer((_, path) => path == "/jwks" ? jwks : null);
        var options = CliOptions.Parse([
            "mcp", "--workspace", "w", "--archive", "a.json", "--http", "--oidc-issuer", server.BaseUrl,
            "--oidc-audience", "veloxdev", "--oidc-jwks", server.BaseUrl + "/jwks",
        ]);
        using var authenticator = JwtAuthenticator.CreateAsync(options, CancellationToken.None).GetAwaiter().GetResult();
        var forged = SignJwt(other, "k1", server.BaseUrl, "veloxdev", "mallory", "veloxdev:admin");
        var (principal, reason) = authenticator.ValidateAsync(forged).GetAwaiter().GetResult();
        Assert.IsNull(principal);
        Assert.IsFalse(string.IsNullOrWhiteSpace(reason));
    }

    [TestMethod]
    public void TaskStorePersistsOwner()
    {
        using var workspace = new TempCliWorkspace();
        var store = new TaskStore(workspace.Path);
        var created = store.Create("owned task", null, "{}", "{}", null, "alice");
        Assert.AreEqual("alice", store.Read(created.Id).Owner);
        Assert.AreEqual("alice", store.List().Tasks.Single().Owner);
        StringAssert.Contains(
            File.ReadAllText(Path.Combine(workspace.Path, "tasks", created.Id, ".task.json")), "\"owner\": \"alice\"");

        var unowned = store.CreateOrGet("unowned task", null, "{}", "{}");
        Assert.IsNull(unowned.Metadata.Owner);
        Assert.IsFalse(File.ReadAllText(Path.Combine(workspace.Path, "tasks", unowned.Metadata.Id, ".task.json")).Contains("owner"));
    }

    [TestMethod]
    public void AuditLogWritesJsonLinesAndFailsExplicitly()
    {
        using var workspace = new TempCliWorkspace();
        var path = workspace.File("audit.jsonl");
        using var audit = new CliAudit(path, otlpEndpoint: null);
        var principal = new CliPrincipal("alice", "token", new HashSet<string> { "read" });
        audit.ToolCall(principal, "ListTasks", null, "read", true, 1.5, 42, "{}", null);
        audit.AuthFailure("invalid_token", "127.0.0.1", "/", "GET");
        var lines = File.ReadAllLines(path);
        Assert.AreEqual(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.AreEqual("tool.call", first.RootElement.GetProperty("event").GetString());
        Assert.AreEqual("alice", first.RootElement.GetProperty("principal").GetString());
        using var second = JsonDocument.Parse(lines[1]);
        Assert.AreEqual("auth.failure", second.RootElement.GetProperty("event").GetString());

        // 审计目标不可写时必须抛错，调用方据此显式报错。
        File.Delete(path);
        Directory.CreateDirectory(path);
        var threw = false;
        try { audit.ToolCall(principal, "ListTasks", null, "read", true, 1, 1, "{}", null); }
        catch { threw = true; }
        Assert.IsTrue(threw, "a failed audit append must surface as an exception");
    }


    [TestMethod]
    public void CertificateProviderLoadsPemChainAndPkcs12Chain()
    {
        using var workspace = new TempCliWorkspace();
        using var root = CliTestCertificates.CreateCa();
        using var intermediate = CliTestCertificates.CreateIntermediateCa(root);
        using var leaf = CliTestCertificates.CreateServerCertificate(intermediate);
        var certPath = workspace.File("fullchain.pem");
        var keyPath = workspace.File("server.key");
        CliTestCertificates.WriteFullchainPem(leaf, [intermediate], certPath, keyPath);
        var options = CliOptions.Parse([
            "mcp", "--workspace", workspace.Path, "--archive", "a.json", "--http",
            "--http-token", "secret-token-0123456789", "--http-cert-pem", certPath, "--http-key-pem", keyPath,
        ]);
        using (var chain = new X509Chain())
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.ExtraStore.Add(intermediate);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            Assert.IsTrue(chain.Build(leaf), string.Join(",", chain.ChainStatus.Select(status => status.Status)));
        }
        var provider = new ReloadingCertificateProvider(options);
        Assert.AreEqual(leaf.Thumbprint, provider.Current.Thumbprint);
        Assert.AreEqual(1, provider.Chain.Count, "the PEM intermediate should be loaded into the chain");
        Assert.AreEqual(intermediate.Thumbprint, provider.Chain[0].Thumbprint);

        var pfxPath = workspace.File("server.pfx");
        CliTestCertificates.ExportPfx(leaf, [intermediate], "pass", pfxPath);
        var pfxOptions = CliOptions.Parse([
            "mcp", "--workspace", workspace.Path, "--archive", "a.json", "--http",
            "--http-token", "secret-token-0123456789", "--http-cert", pfxPath,
            "--http-cert-password", "pass",
        ]);
        var pfxProvider = new ReloadingCertificateProvider(pfxOptions);
        Assert.AreEqual(leaf.Thumbprint, pfxProvider.Current.Thumbprint);
        Assert.AreEqual(1, pfxProvider.Chain.Count, "the PKCS#12 intermediate should be loaded into the chain");
        Assert.AreEqual(intermediate.Thumbprint, pfxProvider.Chain[0].Thumbprint);
    }

    [TestMethod]
    public void CertPasswordComesFromEnvironmentWhenNoFileIsGiven()
    {
        var previous = Environment.GetEnvironmentVariable("VELOXDEV_HTTP_CERT_PASSWORD");
        try
        {
            Environment.SetEnvironmentVariable("VELOXDEV_HTTP_CERT_PASSWORD", "env-cert-pass");
            var options = CliOptions.Parse([
                "mcp", "--workspace", "w", "--archive", "a.json", "--http",
                "--http-token", "secret-token-0123456789", "--http-cert", "server.pfx",
            ]);
            Assert.AreEqual("env-cert-pass", options.HttpCertPassword);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VELOXDEV_HTTP_CERT_PASSWORD", previous);
        }
    }

    [TestMethod]
    public void UnixSecretPermissionsRejectGroupOrOtherAccess()
    {
        if (OperatingSystem.IsWindows()) return; // Windows ACLs are owned by the deployment platform.
        var path = TestPaths.CreateFile("veloxdev", ".tmp");
        try
        {
            File.WriteAllText(path, "secret");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Assert.ThrowsExactly<CliUsageException>(() => SecretFiles.EnsurePrivate(path, strict: true, "Token file"));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            SecretFiles.EnsurePrivate(path, strict: true, "Token file");
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void HostConfigParsesTheCloudSecurityKeys()
    {
        var thumbprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cert"))).ToLowerInvariant();
        var path = TestPaths.CreateFile("veloxdev", ".tmp");
        try
        {
            File.WriteAllText(path, $$"""
                {
                  "http": true,
                  "httpHost": "0.0.0.0",
                  "httpTokenFile": "token.txt",
                  "httpCredentialsFile": "credentials.json",
                  "httpTrustedProxies": ["10.0.0.0/8", "127.0.0.1"],
                  "httpAuthMaxFailures": 7,
                  "httpAuthFailureWindowSeconds": 30,
                  "httpTlsMinVersion": "1.3",
                  "httpClientCa": "ca.pem",
                  "httpClientCertThumbprints": ["{{thumbprint}}"],
                  "httpClientScopes": "read,execute",
                  "httpCertPasswordFile": "cert.pass",
                  "oidcIssuer": "https://idp.example.com",
                  "oidcAudience": "veloxdev",
                  "oidcJwks": "https://idp.example.com/keys",
                  "oidcScopePrefix": "veloxdev:",
                  "auditFile": "audit/audit.jsonl",
                  "auditOtlpEndpoint": "http://collector:4318/v1/logs"
                }
                """);
            var config = HostConfig.Load(path);
            Assert.AreEqual(2, config.HttpTrustedProxies.Count);
            Assert.AreEqual(7, config.HttpAuthMaxFailures);
            Assert.AreEqual(30, config.HttpAuthFailureWindowSeconds);
            Assert.AreEqual("1.3", config.HttpTlsMinVersion);
            Assert.AreEqual(1, config.HttpClientCertThumbprints.Count);
            Assert.AreEqual("read,execute", config.HttpClientScopes);
            Assert.AreEqual("https://idp.example.com", config.OidcIssuer);
            Assert.AreEqual("veloxdev", config.OidcAudience);
            Assert.AreEqual("https://idp.example.com/keys", config.OidcJwks);
            Assert.AreEqual("http://collector:4318/v1/logs", config.AuditOtlpEndpoint);
            Assert.IsTrue(System.IO.Path.IsPathRooted(config.HttpCertPasswordFile));
            Assert.IsTrue(System.IO.Path.IsPathRooted(config.AuditFile));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public async Task JwtAuthenticatorAcceptsEs256AndOidcDiscovery()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ecdsa.ExportParameters(false);
        var jwks = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["keys"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["kty"] = "EC",
                    ["crv"] = "P-256",
                    ["use"] = "sig",
                    ["alg"] = "ES256",
                    ["kid"] = "e1",
                    ["x"] = Base64UrlEncoder.Encode(parameters.Q.X!),
                    ["y"] = Base64UrlEncoder.Encode(parameters.Q.Y!),
                },
            },
        });
        LoopbackJsonServer? server = null;
        server = new LoopbackJsonServer((_, path) => path switch
        {
            "/.well-known/openid-configuration" => JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["issuer"] = server!.BaseUrl,
                ["jwks_uri"] = server.BaseUrl + "/keys",
            }),
            "/keys" => jwks,
            _ => null,
        });
        using (server)
        {
            var options = CliOptions.Parse([
                "mcp", "--workspace", "w", "--archive", "a.json", "--http",
                "--oidc-issuer", server.BaseUrl, "--oidc-audience", "veloxdev",
            ]);
            using var authenticator = await JwtAuthenticator.CreateAsync(options, CancellationToken.None);
            var handler = new JsonWebTokenHandler();
            var token = handler.CreateToken(new SecurityTokenDescriptor
            {
                Issuer = server.BaseUrl,
                Audience = "veloxdev",
                Subject = new ClaimsIdentity([new Claim("sub", "ecdsa-user"), new Claim("scp", "veloxdev:read")]),
                NotBefore = DateTimeOffset.UtcNow.AddMinutes(-1).UtcDateTime,
                Expires = DateTimeOffset.UtcNow.AddMinutes(5).UtcDateTime,
                SigningCredentials = new SigningCredentials(
                    new ECDsaSecurityKey(ecdsa) { KeyId = "e1" }, SecurityAlgorithms.EcdsaSha256),
            });
            var (principal, reason) = await authenticator.ValidateAsync(token);
            Assert.IsNotNull(principal, reason);
            Assert.AreEqual("ecdsa-user", principal!.Subject);
            Assert.IsTrue(principal.HasScope("read"));
        }
    }

    [TestMethod]
    public async Task StrictSecurityRejectsShortLegacyTokensAndCredentialsMapClientCertificates()
    {
        using var workspace = new TempCliWorkspace();
        var shortToken = workspace.File("short.txt");
        File.WriteAllText(shortToken, "too-short");
        var strictOptions = CliOptions.Parse([
            "mcp", "--workspace", workspace.Path, "--archive", "a.json", "--http",
            "--http-token-file", shortToken, "--strict-security",
        ]);
        var strictFailure = false;
        try { await CredentialStore.CreateAsync(strictOptions, CancellationToken.None); }
        catch (CliUsageException) { strictFailure = true; }
        Assert.IsTrue(strictFailure, "strict security must refuse tokens shorter than 16 characters");

        using var ca = CliTestCertificates.CreateCa();
        using var clientCert = CliTestCertificates.CreateClientCertificate(ca, "team-a");
        var caPath = workspace.File("ca.pem");
        CliTestCertificates.WriteCertificatePem(ca, caPath);
        var thumbprint = CliTestCertificates.ThumbprintSha256(clientCert);
        var credentialsPath = workspace.File("credentials.json");
        File.WriteAllText(credentialsPath, $$"""
            {
              "clientCertificates": [
                { "sha256": "{{thumbprint}}", "subject": "team-a-id", "scopes": ["read", "write"] }
              ]
            }
            """);
        var options = CliOptions.Parse([
            "mcp", "--workspace", workspace.Path, "--archive", "a.json", "--http",
            "--http-credentials-file", credentialsPath, "--http-client-ca", caPath,
        ]);
        using var store = await CredentialStore.CreateAsync(options, CancellationToken.None);
        Assert.IsTrue(store.RequiresClientCertificate);
        var context = new DefaultHttpContext();
        context.Connection.ClientCertificate = clientCert;
        var principal = store.Authenticate(context, out var reason);
        Assert.IsNotNull(principal, reason);
        Assert.AreEqual("team-a-id", principal!.Subject);
        Assert.AreEqual("mtls", principal.AuthMethod);
        CollectionAssert.AreEquivalent(new[] { "read", "write" }, principal.Scopes.ToArray());

        var missing = new DefaultHttpContext();
        Assert.IsNull(store.Authenticate(missing, out reason));
        Assert.AreEqual("missing_credentials", reason);
    }

    private static string JwksJson(params (string Kid, RSA Key)[] keys)
    {
        var entries = keys.Select(item =>
        {
            var parameters = item.Key.ExportParameters(false);
            return new Dictionary<string, object?>
            {
                ["kty"] = "RSA",
                ["use"] = "sig",
                ["alg"] = "RS256",
                ["kid"] = item.Kid,
                ["n"] = Base64UrlEncoder.Encode(parameters.Modulus!),
                ["e"] = Base64UrlEncoder.Encode(parameters.Exponent!),
            };
        });
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["keys"] = entries });
    }

    private static string SignJwt(
        RSA key, string kid, string issuer, string audience, string subject, string scope,
        DateTimeOffset? expires = null)
    {
        var handler = new JsonWebTokenHandler();
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([
                new Claim("sub", subject),
                new Claim("scope", scope),
            ]),
            NotBefore = DateTimeOffset.UtcNow.AddMinutes(-1).UtcDateTime,
            Expires = (expires ?? DateTimeOffset.UtcNow.AddMinutes(5)).UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(key) { KeyId = kid }, SecurityAlgorithms.RsaSha256),
        };
        return handler.CreateToken(descriptor);
    }

    private static string UnsignedToken(string issuer, string audience, string subject)
    {
        static string Encode(string value)
            => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = Encode("""{"alg":"none","typ":"JWT"}""");
        var payload = Encode(JsonSerializer.Serialize(new
        {
            sub = subject,
            iss = issuer,
            aud = audience,
            exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
        }));
        return header + "." + payload + ".";
    }
}

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace VeloxDev.Cli.Test;

/// <summary>End-to-end process tests for the HTTP deployment modes: auth, TLS, mTLS, OIDC, proxy, audit, limits.</summary>
[TestClass]
public class HttpSecurityEndToEndTests
{
    [TestMethod]
    public async Task TokenFileRotatesWithoutRestartAndAuditTrailCoversAuthAndCalls()
    {
        using var workspace = new TempCliWorkspace();
        var tokenFile = workspace.File("token.txt");
        var oldToken = "first-token-0123456789abcdef";
        var newToken = "second-token-fedcba9876543210-longer-value";
        CliTestProcess.WriteSecretFile(tokenFile, oldToken);
        var auditPath = workspace.File("audit.jsonl");
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile, "--audit-file", auditPath,
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);

            using var bad = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            bad.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong-token");
            using var badResponse = await http.SendAsync(bad);
            Assert.AreEqual(HttpStatusCode.Unauthorized, badResponse.StatusCode);

            await using (var client = await CliTestProcess.ConnectAsync(baseUrl, oldToken))
            {
                var info = await CliTestProcess.CallToolAsync(client, "WorkspaceInfo");
                StringAssert.Contains(info, "\"status\": \"ok\"");
            }

            CliTestProcess.WriteSecretFile(tokenFile, newToken);
            using var oldRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            oldRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + oldToken);
            using var oldResponse = await http.SendAsync(oldRequest);
            Assert.AreEqual(HttpStatusCode.Unauthorized, oldResponse.StatusCode);

            using var newRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            newRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + newToken);
            using var newResponse = await http.SendAsync(newRequest);
            Assert.AreEqual(HttpStatusCode.OK, newResponse.StatusCode);

            var audit = File.ReadAllText(auditPath);
            StringAssert.Contains(audit, "\"event\":\"auth.failure\"");
            StringAssert.Contains(audit, "\"reason\":\"invalid_token\"");
            StringAssert.Contains(audit, "\"event\":\"tool.call\"");
            StringAssert.Contains(audit, "\"tool\":\"WorkspaceInfo\"");
            StringAssert.Contains(audit, "\"principal\":\"default\"");
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task ScopedTokensEnforceToolScopesOwnershipAndVisibility()
    {
        using var workspace = new TempCliWorkspace();
        var credentialsPath = workspace.File("credentials.json");
        const string alice = "alice-token-0123456789abcdef";
        const string bob = "bob-token-0123456789abcdef";
        const string auditor = "auditor-token-0123456789abcdef";
        const string carol = "carol-token-0123456789abcdef";
        const string admin = "admin-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(credentialsPath, $$"""
            {
              "tokens": [
                { "id": "alice", "token": "{{alice}}", "subject": "alice", "scopes": ["read", "write"] },
                { "id": "bob", "token": "{{bob}}", "subject": "bob", "scopes": ["read", "write"] },
                { "id": "auditor", "token": "{{auditor}}", "subject": "auditor", "scopes": ["read"] },
                { "id": "carol", "token": "{{carol}}", "subject": "carol", "scopes": ["write"] },
                { "id": "admin", "token": "{{admin}}", "subject": "admin", "scopes": ["read", "write", "execute", "admin"] }
              ]
            }
            """);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-credentials-file", credentialsPath,
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            string taskId;

            await using (var aliceClient = await CliTestProcess.ConnectAsync(baseUrl, alice))
            {
                var created = await CliTestProcess.CallToolAsync(aliceClient, "CreateTask",
                    new Dictionary<string, object?> { ["description"] = "alice task" });
                using var createdJson = CliTestProcess.ParseJson(created);
                taskId = createdJson.RootElement.GetProperty("task").GetProperty("id").GetString()!;
                Assert.AreEqual("alice", createdJson.RootElement.GetProperty("task").GetProperty("owner").GetString());

                var nodes = await CliTestProcess.CallToolAsync(aliceClient, "ListNodes",
                    new Dictionary<string, object?> { ["taskId"] = taskId });
                Assert.IsFalse(nodes.Contains("\"status\": \"denied\""), nodes);

                var rename = await CliTestProcess.CallToolAsync(aliceClient, "RenameTask",
                    new Dictionary<string, object?> { ["taskId"] = taskId, ["description"] = "x" });
                StringAssert.Contains(rename, "\"status\": \"denied\"");
                StringAssert.Contains(rename, "admin");
            }

            await using (var bobClient = await CliTestProcess.ConnectAsync(baseUrl, bob))
            {
                var list = await CliTestProcess.CallToolAsync(bobClient, "ListTasks");
                using var listJson = CliTestProcess.ParseJson(list);
                Assert.AreEqual(0, listJson.RootElement.GetProperty("total").GetInt32());

                var nodes = await CliTestProcess.CallToolAsync(bobClient, "ListNodes",
                    new Dictionary<string, object?> { ["taskId"] = taskId });
                StringAssert.Contains(nodes, "\"status\": \"denied\"");

                var describe = await CliTestProcess.CallToolAsync(bobClient, "DescribeTask",
                    new Dictionary<string, object?> { ["taskId"] = taskId });
                StringAssert.Contains(describe, "\"status\": \"denied\"");

                var resource = await CliTestProcess.ReadResourceAsync(bobClient, "veloxdev://tasks");
                using var resourceJson = CliTestProcess.ParseJson(resource);
                Assert.AreEqual(0, resourceJson.RootElement.GetProperty("tasks").GetArrayLength());
            }

            await using (var auditorClient = await CliTestProcess.ConnectAsync(baseUrl, auditor))
            {
                var create = await CliTestProcess.CallToolAsync(auditorClient, "CreateTask",
                    new Dictionary<string, object?> { ["description"] = "not allowed" });
                StringAssert.Contains(create, "\"status\": \"denied\"");
                StringAssert.Contains(create, "write");
            }

            await using (var carolClient = await CliTestProcess.ConnectAsync(baseUrl, carol))
            {
                var create = await CliTestProcess.CallToolAsync(carolClient, "CreateTask",
                    new Dictionary<string, object?> { ["description"] = "carol task" });
                StringAssert.Contains(create, "\"status\": \"ok\"");
                var list = await CliTestProcess.CallToolAsync(carolClient, "ListTasks");
                StringAssert.Contains(list, "\"status\": \"denied\"");
            }

            using (var metricsRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics"))
            {
                metricsRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + carol);
                using var response = await http.SendAsync(metricsRequest);
                Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
            }

            using (var metricsRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics"))
            {
                metricsRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + auditor);
                using var response = await http.SendAsync(metricsRequest);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            }

            await using (var adminClient = await CliTestProcess.ConnectAsync(baseUrl, admin))
            {
                var list = await CliTestProcess.CallToolAsync(adminClient, "ListTasks");
                using var listJson = CliTestProcess.ParseJson(list);
                // alice 的任务和 carol 之前创建的任务都对 admin 可见。
                Assert.AreEqual(2, listJson.RootElement.GetProperty("total").GetInt32());

                var delete = await CliTestProcess.CallToolAsync(adminClient, "DeleteTask",
                    new Dictionary<string, object?> { ["taskId"] = taskId, ["permanently"] = true });
                using var deleteJson = CliTestProcess.ParseJson(delete);
                Assert.AreEqual("ok", deleteJson.RootElement.GetProperty("status").GetString());
            }
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task RateLimitCoversEveryEndpointAndFailedLoginsLockOutPerIp()
    {
        using var first = new TempCliWorkspace();
        var tokenFile = first.File("token.txt");
        const string validToken = "valid-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, validToken);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var rateProcess = CliTestProcess.Start(first.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile, "--http-rate-limit", "5",
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 10; i++)
            {
                using var response = await http.GetAsync(baseUrl + "/health");
                statuses.Add(response.StatusCode);
            }

            Assert.IsTrue(statuses.Contains(HttpStatusCode.OK), "initial requests should succeed");
            Assert.IsTrue(statuses.Contains(HttpStatusCode.TooManyRequests),
                "/health must also pass through the global rate limiter: " + string.Join(",", statuses));
        }
        finally
        {
            await CliTestProcess.StopAsync(rateProcess);
        }

        using var second = new TempCliWorkspace();
        var lockTokenFile = second.File("token.txt");
        CliTestProcess.WriteSecretFile(lockTokenFile, validToken);
        var lockPort = CliTestProcess.FreePort();
        var lockUrl = $"http://127.0.0.1:{lockPort}";
        using var lockProcess = CliTestProcess.Start(second.Path, [
            "--http", "--http-port", lockPort.ToString(), "--http-token-file", lockTokenFile,
            "--http-auth-max-failures", "3", "--http-auth-failure-window-seconds", "60",
        ]);
        try
        {
            await CliTestProcess.WaitHealthyAsync(lockUrl, http);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var bad = new HttpRequestMessage(HttpMethod.Get, lockUrl + "/metrics");
                bad.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong-token");
                using var response = await http.SendAsync(bad);
                Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
            }

            using var blocked = new HttpRequestMessage(HttpMethod.Get, lockUrl + "/metrics");
            blocked.Headers.TryAddWithoutValidation("Authorization", "Bearer " + validToken);
            using var blockedResponse = await http.SendAsync(blocked);
            Assert.AreEqual(HttpStatusCode.TooManyRequests, blockedResponse.StatusCode);
        }
        finally
        {
            await CliTestProcess.StopAsync(lockProcess);
        }
    }

    [TestMethod]
    public async Task TlsReloadsCertificateAndSetsSecurityHeaders()
    {
        using var workspace = new TempCliWorkspace();
        using var ca = CliTestCertificates.CreateCa();
        using var certA = CliTestCertificates.CreateServerCertificate(ca, "server-a");
        using var certB = CliTestCertificates.CreateServerCertificate(ca, "server-b");
        var certPath = workspace.File("server.pem");
        var keyPath = workspace.File("server.key");
        CliTestCertificates.WritePemPair(certA, certPath, keyPath);
        var tokenFile = workspace.File("token.txt");
        const string token = "tls-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile,
            "--http-cert-pem", certPath, "--http-key-pem", keyPath, "--http-tls-min-version", "1.2",
        ]);
        try
        {
            using (var handler = CliTestCertificates.HandlerAccepting(certA))
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) })
            {
                await CliTestProcess.WaitHealthyAsync(baseUrl, http);
                using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                using var response = await http.SendAsync(request);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.IsTrue(response.Headers.Contains("Strict-Transport-Security"));
                Assert.IsTrue(response.Headers.TryGetValues("Strict-Transport-Security", out var hsts)
                              && hsts.Single().Contains("max-age="));
                Assert.IsFalse(response.Headers.Contains("Server"), "Kestrel should not advertise Server");
            }

            Thread.Sleep(150);
            CliTestCertificates.WritePemPair(certB, certPath, keyPath);

            using (var handlerB = CliTestCertificates.HandlerAccepting(certB))
            using (var httpB = new HttpClient(handlerB) { Timeout = TimeSpan.FromSeconds(20) })
            {
                await CliTestProcess.WaitHealthyAsync(baseUrl, httpB);
            }

            using (var handlerA = CliTestCertificates.HandlerAccepting(certA))
            using (var httpA = new HttpClient(handlerA) { Timeout = TimeSpan.FromSeconds(10) })
            {
                var oldCertAccepted = true;
                try
                {
                    using var response = await httpA.GetAsync(baseUrl + "/health");
                    oldCertAccepted = response.IsSuccessStatusCode;
                }
                catch (HttpRequestException)
                {
                    oldCertAccepted = false;
                }

                Assert.IsFalse(oldCertAccepted, "the replaced certificate must stop being accepted");
            }
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task MtlsRequiresATrustedClientCertificateAndCarriesItsIdentity()
    {
        using var workspace = new TempCliWorkspace();
        using var ca = CliTestCertificates.CreateCa();
        using var otherCa = CliTestCertificates.CreateCa("Other CA");
        using var serverCert = CliTestCertificates.CreateServerCertificate(ca);
        using var teamCert = CliTestCertificates.CreateClientCertificate(ca, "team-a");
        using var foreignCert = CliTestCertificates.CreateClientCertificate(otherCa, "foreign");
        var certPath = workspace.File("server.pem");
        var keyPath = workspace.File("server.key");
        var caPath = workspace.File("ca.pem");
        CliTestCertificates.WritePemPair(serverCert, certPath, keyPath);
        CliTestCertificates.WriteCertificatePem(ca, caPath);
        var auditPath = workspace.File("audit.jsonl");
        var port = CliTestProcess.FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-cert-pem", certPath, "--http-key-pem", keyPath,
            "--http-client-ca", caPath, "--http-client-scopes", "read,write", "--audit-file", auditPath,
        ]);
        try
        {
            using (var handler = CliTestCertificates.HandlerWithClientCertificate(serverCert, teamCert))
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) })
            {
                await CliTestProcess.WaitHealthyAsync(baseUrl, http);
                await using var client = await CliTestProcess.ConnectAsync(baseUrl, bearerToken: null, httpClient: http);
                var created = await CliTestProcess.CallToolAsync(client, "CreateTask",
                    new Dictionary<string, object?> { ["description"] = "mtls task" });
                using var json = CliTestProcess.ParseJson(created);
                Assert.AreEqual("team-a", json.RootElement.GetProperty("task").GetProperty("owner").GetString());
            }

            using (var noCertHandler = CliTestCertificates.HandlerWithClientCertificate(serverCert, null))
            using (var http = new HttpClient(noCertHandler) { Timeout = TimeSpan.FromSeconds(10) })
            {
                await AssertRequestFailsAsync(http, baseUrl + "/health");
            }

            using (var foreignHandler = CliTestCertificates.HandlerWithClientCertificate(serverCert, foreignCert))
            using (var http = new HttpClient(foreignHandler) { Timeout = TimeSpan.FromSeconds(10) })
            {
                await AssertRequestFailsAsync(http, baseUrl + "/health");
            }
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task OidcJwtBearerAuthorizesScopedCallsAndRejectsBadTokens()
    {
        using var workspace = new TempCliWorkspace();
        using var key = RSA.Create(2048);
        var parameters = key.ExportParameters(false);
        var jwks = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["keys"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["kty"] = "RSA",
                    ["use"] = "sig",
                    ["alg"] = "RS256",
                    ["kid"] = "k1",
                    ["n"] = Base64UrlEncoder.Encode(parameters.Modulus!),
                    ["e"] = Base64UrlEncoder.Encode(parameters.Exponent!),
                },
            },
        });
        using var oidcServer = new LoopbackJsonServer((_, path) => path == "/jwks" ? jwks : null);
        var issuer = oidcServer.BaseUrl;
        var tokenFile = workspace.File("dummy.txt");
        CliTestProcess.WriteSecretFile(tokenFile, "unused-token-0123456789");
        var auditPath = workspace.File("audit.jsonl");
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(),
            "--oidc-issuer", issuer, "--oidc-audience", "veloxdev", "--oidc-jwks", issuer + "/jwks",
            "--audit-file", auditPath,
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            var writer = SignJwt(key, issuer);
            var writerToken = writer("oidc-alice", "veloxdev:read veloxdev:write");
            await using (var client = await CliTestProcess.ConnectAsync(baseUrl, writerToken))
            {
                var created = await CliTestProcess.CallToolAsync(client, "CreateTask",
                    new Dictionary<string, object?> { ["description"] = "oidc task" });
                using var json = CliTestProcess.ParseJson(created);
                Assert.AreEqual("oidc-alice", json.RootElement.GetProperty("task").GetProperty("owner").GetString());
            }

            var readerToken = writer("oidc-reader", "veloxdev:read");
            await using (var client = await CliTestProcess.ConnectAsync(baseUrl, readerToken))
            {
                var list = await CliTestProcess.CallToolAsync(client, "ListTasks");
                StringAssert.Contains(list, "\"status\": \"ok\"");
                var create = await CliTestProcess.CallToolAsync(client, "CreateTask",
                    new Dictionary<string, object?> { ["description"] = "reader cannot write" });
                StringAssert.Contains(create, "\"status\": \"denied\"");
            }

            var wrongAudience = SignJwt(key, issuer, audience: "someone-else")("oidc-x", "veloxdev:read");
            using var badRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            badRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + wrongAudience);
            using var badResponse = await http.SendAsync(badRequest);
            Assert.AreEqual(HttpStatusCode.Unauthorized, badResponse.StatusCode);

            var expired = SignJwt(key, issuer, expires: DateTimeOffset.UtcNow.AddMinutes(-5))("oidc-x", "veloxdev:read");
            using var expiredRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            expiredRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + expired);
            using var expiredResponse = await http.SendAsync(expiredRequest);
            Assert.AreEqual(HttpStatusCode.Unauthorized, expiredResponse.StatusCode);

            var audit = File.ReadAllText(auditPath);
            StringAssert.Contains(audit, "\"event\":\"auth.failure\"");
            StringAssert.Contains(audit, "\"principal\":\"oidc-alice\"");
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task TrustedProxyAllowsIngressTlsTerminationAndIgnoresUntrustedHeaders()
    {
        using var workspace = new TempCliWorkspace();
        var tokenFile = workspace.File("token.txt");
        const string token = "proxy-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-host", "0.0.0.0", "--http-port", port.ToString(),
            "--http-token-file", tokenFile, "--http-trusted-proxy", "127.0.0.1", "--strict-security",
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);

            using var plainRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            plainRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var plainResponse = await http.SendAsync(plainRequest);
            Assert.AreEqual(HttpStatusCode.BadRequest, plainResponse.StatusCode);

            using var forwardedRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            forwardedRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            forwardedRequest.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
            forwardedRequest.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.9");
            using var forwardedResponse = await http.SendAsync(forwardedRequest);
            Assert.AreEqual(HttpStatusCode.OK, forwardedResponse.StatusCode);
            Assert.IsTrue(forwardedResponse.Headers.Contains("Strict-Transport-Security"));
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }

        using var second = new TempCliWorkspace();
        var secondTokenFile = second.File("token.txt");
        CliTestProcess.WriteSecretFile(secondTokenFile, token);
        var secondPort = CliTestProcess.FreePort();
        var secondUrl = $"http://127.0.0.1:{secondPort}";
        using var untrustedProcess = CliTestProcess.Start(second.Path, [
            "--http", "--http-host", "0.0.0.0", "--http-port", secondPort.ToString(),
            "--http-token-file", secondTokenFile, "--http-trusted-proxy", "10.99.99.99", "--strict-security",
        ]);
        try
        {
            await CliTestProcess.WaitHealthyAsync(secondUrl, http);
            using var request = new HttpRequestMessage(HttpMethod.Get, secondUrl + "/metrics");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.9");
            using var response = await http.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await CliTestProcess.StopAsync(untrustedProcess);
        }
    }

    [TestMethod]
    public async Task AuditOtlpEndpointReceivesMirroredFailureRecords()
    {
        using var workspace = new TempCliWorkspace();
        using var collector = new LoopbackJsonServer((method, path) =>
            method == "POST" && path == "/v1/logs" ? "{}" : null);
        var tokenFile = workspace.File("token.txt");
        CliTestProcess.WriteSecretFile(tokenFile, "otlp-token-0123456789abcdef");
        var auditPath = workspace.File("audit.jsonl");
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile,
            "--audit-file", auditPath, "--audit-otlp-endpoint", collector.BaseUrl + "/v1/logs",
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong");
            using var response = await http.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);

            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (collector.Requests.Count == 0 && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(50);
            Assert.IsTrue(collector.Requests.Count > 0, "the OTLP collector should receive a log record");
            var body = collector.Requests[0].Body;
            StringAssert.Contains(body, "resourceLogs");
            StringAssert.Contains(body, "auth.failure");
            StringAssert.Contains(body, "veloxdev-cli");
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task AuditWriteFailureIsSurfacedToTheToolCaller()
    {
        using var workspace = new TempCliWorkspace();
        var tokenFile = workspace.File("token.txt");
        const string token = "audit-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var auditPath = workspace.File("audit.jsonl");
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile, "--audit-file", auditPath,
        ]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            await using var client = await CliTestProcess.ConnectAsync(baseUrl, token);
            File.Delete(auditPath);
            Directory.CreateDirectory(auditPath);
            var response = await CliTestProcess.CallToolAsync(client, "ListTasks");
            StringAssert.Contains(response, "Audit log write failed");
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public void KubernetesAndContainerManifestsDeclareTheSecurityContract()
    {
        var root = CliTestProcess.RepoRoot();
        var deployment = File.ReadAllText(Path.Combine(root, "Src", "Cli", "deploy", "kubernetes", "deployment.yaml"));
        var configMap = File.ReadAllText(Path.Combine(root, "Src", "Cli", "deploy", "kubernetes", "configmap.yaml"));
        var networkPolicy = File.ReadAllText(Path.Combine(root, "Src", "Cli", "deploy", "kubernetes", "networkpolicy.yaml"));
        var kustomization = File.ReadAllText(Path.Combine(root, "Src", "Cli", "deploy", "kubernetes", "kustomization.yaml"));
        var dockerfile = File.ReadAllText(Path.Combine(root, "Src", "Cli", "Dockerfile.router"));

        StringAssert.Contains(deployment, "runAsNonRoot: true");
        StringAssert.Contains(deployment, "readOnlyRootFilesystem: true");
        StringAssert.Contains(deployment, "allowPrivilegeEscalation: false");
        StringAssert.Contains(deployment, "seccompProfile:");
        StringAssert.Contains(deployment, "automountServiceAccountToken: false");
        StringAssert.Contains(deployment, "drop: [\"ALL\"]");
        StringAssert.Contains(deployment, "path: /health");
        StringAssert.Contains(deployment, "path: /ready");
        StringAssert.Contains(deployment, "args: [\"mcp\", \"--config\", \"/etc/veloxdev/host.json\"]");
        StringAssert.Contains(deployment, "secretName: veloxdev-cli-auth");

        StringAssert.Contains(configMap, "strictSecurity\": true");
        StringAssert.Contains(configMap, "httpTrustedProxies");
        StringAssert.Contains(configMap, "httpTokenFile");
        Assert.IsFalse(configMap.Contains("\"httpToken\":"), "the config map must not carry an inline token");

        StringAssert.Contains(networkPolicy, "policyTypes:");
        StringAssert.Contains(kustomization, "deployment.yaml");
        Assert.IsFalse(kustomization.Contains("- secret.example.yaml"));
        StringAssert.Contains(dockerfile, "USER app");
        StringAssert.Contains(dockerfile, "DOTNET_EnableDiagnostics=0");
        StringAssert.Contains(dockerfile, "Src/Cli/VeloxDev.Cli/VeloxDev.Cli.csproj");
    }

    [TestMethod]
    public async Task HostConfigDrivesTheSecuredServer()
    {
        using var workspace = new TempCliWorkspace();
        var tokenFile = workspace.File("token.txt");
        const string token = "config-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var auditPath = workspace.File("audit/audit.jsonl");
        var port = CliTestProcess.FreePort();
        var baseUrl = $"http://127.0.0.1:{port}";
        var configPath = workspace.File("host.json");
        File.WriteAllText(configPath, $$"""
            {
              "workspace": {{JsonSerializer.Serialize(workspace.Path)}},
              "http": true,
              "httpHost": "127.0.0.1",
              "httpPort": {{port}},
              "httpTokenFile": {{JsonSerializer.Serialize(tokenFile)}},
              "strictSecurity": true,
              "auditFile": {{JsonSerializer.Serialize(auditPath)}},
              "logLevel": "warn"
            }
            """);
        using var process = CliTestProcess.Start(workspace.Path, ["--config", configPath]);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var response = await http.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

            using var bad = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            bad.Headers.TryAddWithoutValidation("Authorization", "Bearer wrong-token");
            using var badResponse = await http.SendAsync(bad);
            Assert.AreEqual(HttpStatusCode.Unauthorized, badResponse.StatusCode);
            StringAssert.Contains(File.ReadAllText(auditPath), "\"event\":\"auth.failure\"");
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task HttpsPresentsIntermediateChainAndReloadsItFromFullchainPem()
    {
        using var workspace = new TempCliWorkspace();
        using var root = CliTestCertificates.CreateCa();
        using var intermediate = CliTestCertificates.CreateIntermediateCa(root, "VeloxDev Intermediate 1");
        using var leaf = CliTestCertificates.CreateServerCertificate(intermediate, "chain-a");
        var certPath = workspace.File("fullchain.pem");
        var keyPath = workspace.File("server.key");
        var rootPath = workspace.File("root.pem");
        CliTestCertificates.WriteFullchainPem(leaf, [intermediate], certPath, keyPath);
        CliTestCertificates.WriteCertificatePem(root, rootPath);
        var tokenFile = workspace.File("token.txt");
        const string token = "chain-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile,
            "--http-cert-pem", certPath, "--http-key-pem", keyPath,
        ]);
        try
        {
            using (var handler = CliTestCertificates.HandlerAccepting(leaf))
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) })
            {
                await CliTestProcess.WaitHealthyAsync(baseUrl, http);
                using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                using var response = await http.SendAsync(request);
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            }

            var (ok, output) = await CliTestCertificates.VerifyTlsChainAsync(port, rootPath, "localhost");
            Assert.IsTrue(ok, "chain verification against the root alone must succeed: " + output);
            StringAssert.Contains(output, "chain-a");

            using var intermediate2 = CliTestCertificates.CreateIntermediateCa(root, "VeloxDev Intermediate 2");
            using var leaf2 = CliTestCertificates.CreateServerCertificate(intermediate2, "chain-b");
            Thread.Sleep(150);
            CliTestCertificates.WriteFullchainPem(leaf2, [intermediate2], certPath, keyPath);

            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            (bool Ok, string Output) reloaded = (false, "");
            while (DateTimeOffset.UtcNow < deadline)
            {
                reloaded = await CliTestCertificates.VerifyTlsChainAsync(port, rootPath, "localhost");
                if (reloaded.Ok && reloaded.Output.Contains("chain-b", StringComparison.Ordinal)) break;
                await Task.Delay(150);
            }

            Assert.IsTrue(reloaded.Ok, "the reloaded leaf and intermediate must verify against the root: " + reloaded.Output);
            StringAssert.Contains(reloaded.Output, "chain-b");
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task HttpsSupportsPkcs12WithPasswordFile()
    {
        using var workspace = new TempCliWorkspace();
        using var root = CliTestCertificates.CreateCa();
        using var intermediate = CliTestCertificates.CreateIntermediateCa(root, "VeloxDev PFX Intermediate");
        using var leaf = CliTestCertificates.CreateServerCertificate(intermediate, "pfx-server");
        var pfxPath = workspace.File("server.pfx");
        const string password = "pfx-secret-password";
        CliTestCertificates.ExportPfx(leaf, [intermediate], password, pfxPath);
        var passwordFile = workspace.File("pfx.pass");
        CliTestProcess.WriteSecretFile(passwordFile, password + "\n");
        var rootPath = workspace.File("root.pem");
        CliTestCertificates.WriteCertificatePem(root, rootPath);
        var tokenFile = workspace.File("token.txt");
        const string token = "pfx-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile,
            "--http-cert", pfxPath, "--http-cert-password-file", passwordFile,
        ]);
        try
        {
            using var handler = CliTestCertificates.HandlerAccepting(leaf);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            var (ok, output) = await CliTestCertificates.VerifyTlsChainAsync(port, rootPath, "localhost");
            Assert.IsTrue(ok, "a PKCS#12 certificate collection should include its intermediate: " + output);
            StringAssert.Contains(output, "pfx-server");
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/metrics");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var response = await http.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.IsTrue(response.Headers.Contains("Strict-Transport-Security"));
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    [TestMethod]
    public async Task TlsMinimumVersionRejectsOlderProtocols()
    {
        // macOS 的 SslStream 走 AppleCrypto/SecureTransport，最高 TLS 1.2，TLS 1.3 握不上手。
        if (OperatingSystem.IsMacOS())
            Assert.Inconclusive("The macOS TLS stack does not support TLS 1.3.");

        using var workspace = new TempCliWorkspace();
        using var ca = CliTestCertificates.CreateCa();
        using var cert = CliTestCertificates.CreateServerCertificate(ca);
        var certPath = workspace.File("server.pem");
        var keyPath = workspace.File("server.key");
        CliTestCertificates.WritePemPair(cert, certPath, keyPath);
        var tokenFile = workspace.File("token.txt");
        const string token = "tls13-token-0123456789abcdef";
        CliTestProcess.WriteSecretFile(tokenFile, token);
        var port = CliTestProcess.FreePort();
        var baseUrl = $"https://127.0.0.1:{port}";
        using var process = CliTestProcess.Start(workspace.Path, [
            "--http", "--http-port", port.ToString(), "--http-token-file", tokenFile,
            "--http-cert-pem", certPath, "--http-key-pem", keyPath, "--http-tls-min-version", "1.3",
        ]);
        try
        {
            using (var handler = CliTestCertificates.HandlerAccepting(cert))
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) })
            {
                await CliTestProcess.WaitHealthyAsync(baseUrl, http);
            }

            var tls12Failed = false;
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port);
                using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    EnabledSslProtocols = SslProtocols.Tls12,
                });
            }
            catch (Exception)
            {
                tls12Failed = true;
            }

            Assert.IsTrue(tls12Failed, "a TLS 1.3 minimum server must reject TLS 1.2");

            using var tcp13 = new TcpClient();
            await tcp13.ConnectAsync(IPAddress.Loopback, port);
            using var ssl13 = new SslStream(tcp13.GetStream(), false, (_, _, _, _) => true);
            await ssl13.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls13,
            });
            Assert.AreEqual(SslProtocols.Tls13, ssl13.SslProtocol);
        }
        finally
        {
            await CliTestProcess.StopAsync(process);
        }
    }

    private static async Task AssertRequestFailsAsync(HttpClient http, string url)
    {
        try
        {
            using var response = await http.GetAsync(url);
            Assert.Fail($"Expected the TLS request to fail, but got {(int)response.StatusCode}.");
        }
        catch (HttpRequestException)
        {
            // 握手被拒绝即通过。
        }
    }

    private static Func<string, string, string> SignJwt(
        RSA key, string issuer, string audience = "veloxdev", DateTimeOffset? expires = null)
    {
        var handler = new JsonWebTokenHandler();
        return (subject, scope) => handler.CreateToken(new SecurityTokenDescriptor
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
                new RsaSecurityKey(key) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256),
        });
    }
}

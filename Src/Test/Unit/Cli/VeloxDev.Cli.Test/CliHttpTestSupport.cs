using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

// 测试用的 CLI 进程、TLS 证书、回环 HTTP 服务与 MCP 客户端辅助。
internal static class CliTestProcess
{
    public static (string Cli, string Directory) Locate()
    {
        var testDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = testDirectory.Parent!.Name;
        var overrideRoot = Environment.GetEnvironmentVariable("VELOXDEV_TEST_ROOT");
        DirectoryInfo? root = string.IsNullOrWhiteSpace(overrideRoot)
            ? testDirectory
            : new DirectoryInfo(overrideRoot);
        if (string.IsNullOrWhiteSpace(overrideRoot))
        {
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "VeloxDev.slnx")))
                root = root.Parent;
        }

        Assert.IsNotNull(root, "could not locate VeloxDev.slnx above " + AppContext.BaseDirectory);
        var cliDirectory = TaskRouterTests.CliOutputDirectory(root!.FullName, configuration);
        var cli = Path.Combine(cliDirectory, "veloxdev.dll");
        Assert.IsTrue(File.Exists(cli), $"The CLI was not built at its own output: {cli}");
        return (cli, cliDirectory);
    }

    public static string RepoRoot()
    {
        var testDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var overrideRoot = Environment.GetEnvironmentVariable("VELOXDEV_TEST_ROOT");
        var root = string.IsNullOrWhiteSpace(overrideRoot) ? testDirectory : new DirectoryInfo(overrideRoot);
        if (string.IsNullOrWhiteSpace(overrideRoot))
        {
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "VeloxDev.slnx")))
                root = root.Parent;
        }

        Assert.IsNotNull(root, "could not locate VeloxDev.slnx above " + AppContext.BaseDirectory);
        return root!.FullName;
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // strict-security 在 Unix 上要求密钥文件对组/其他用户不可读；WriteAllText 建出来是 0644。
    public static void WriteSecretFile(string path, string content)
    {
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public static Process Start(string workspace, IEnumerable<string> extraArguments, IDictionary<string, string?>? environment = null)
    {
        var (cli, cliDirectory) = Locate();
        var info = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = cliDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(cli);
        info.ArgumentList.Add("mcp");
        info.ArgumentList.Add("--workspace");
        info.ArgumentList.Add(workspace);
        foreach (var argument in extraArguments) info.ArgumentList.Add(argument);
        info.Environment.Remove("VELOXDEV_MCP_TOKEN");
        info.Environment.Remove("VELOXDEV_HTTP_CERT_PASSWORD");
        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                if (pair.Value is null) info.Environment.Remove(pair.Key);
                else info.Environment[pair.Key] = pair.Value;
            }
        }

        var process = Process.Start(info)!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    public static async Task WaitHealthyAsync(string baseUrl, HttpClient httpClient, int attempts = 80)
    {
        Exception? last = null;
        for (var i = 0; i < attempts; i++)
        {
            try
            {
                using var response = await httpClient.GetAsync(baseUrl.TrimEnd('/') + "/health");
                if (response.IsSuccessStatusCode) return;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(150);
        }

        throw new InvalidOperationException("HTTP server did not become healthy: " + baseUrl, last);
    }

    public static async Task StopAsync(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch { /* best effort */ }
        finally { process.Dispose(); }
    }

    public static async Task<McpClient> ConnectAsync(
        string baseUrl, string? bearerToken = null, HttpClient? httpClient = null,
        IDictionary<string, string>? headers = null)
    {
        var options = new HttpClientTransportOptions
        {
            Endpoint = new Uri(baseUrl.TrimEnd('/') + "/"),
            AdditionalHeaders = headers ?? (bearerToken is null
                ? null
                : new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearerToken }),
        };
        HttpClientTransport transport = httpClient is null
            ? new HttpClientTransport(options)
            : new HttpClientTransport(options, httpClient, NullLoggerFactory.Instance, ownsHttpClient: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        return await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
    }

    public static async Task<string> CallToolAsync(McpClient client, string name, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var result = await client.CallToolAsync(name, arguments ?? new Dictionary<string, object?>(), cancellationToken: timeout.Token);
        return string.Join("", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
    }

    public static async Task<string> ReadResourceAsync(McpClient client, string uri)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await client.ReadResourceAsync(uri, cancellationToken: timeout.Token);
        return string.Join("", result.Contents.OfType<TextResourceContents>().Select(content => content.Text));
    }

    public static JsonDocument ParseJson(string text) => JsonDocument.Parse(text);

    public static string JsonString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}

internal sealed class TempCliWorkspace : IDisposable
{
    public TempCliWorkspace(string prefix = "veloxdev-http-")
    {
        Path = System.IO.Path.Combine(TestPaths.Temp, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* a child may still release a handle */ }
    }
}

// 生成 CA、服务器证书与客户端证书；不依赖外部工具。
internal static class CliTestCertificates
{
    // macOS 不支持 EphemeralKeySet，只能落到临时密钥文件；Windows/Linux 保持内存密钥。
    private static X509KeyStorageFlags KeyStorageFlags
        => X509KeyStorageFlags.Exportable
           | (OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);

    public static X509Certificate2 CreateCa(string name = "VeloxDev Test CA")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60));
    }

    public static X509Certificate2 CreateServerCertificate(
        X509Certificate2 ca, string commonName = "localhost")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={commonName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        var eku = new OidCollection { new("1.3.6.1.5.5.7.3.1") };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(
            X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());

        var serial = RandomSerial();
        using var issued = request.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), serial);
        using var withKey = issued.CopyWithPrivateKey(rsa);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pkcs12), null, KeyStorageFlags);
    }

    public static X509Certificate2 CreateClientCertificate(X509Certificate2 ca, string commonName)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={commonName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var eku = new OidCollection { new("1.3.6.1.5.5.7.3.2") };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(
            X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var serial = RandomSerial();
        using var issued = request.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), serial);
        using var withKey = issued.CopyWithPrivateKey(rsa);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pkcs12), null, KeyStorageFlags);
    }

    public static X509Certificate2 CreateIntermediateCa(X509Certificate2 root, string name = "VeloxDev Intermediate CA")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(
            X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        using var issued = request.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(50), RandomSerial());
        using var withKey = issued.CopyWithPrivateKey(rsa);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pkcs12), null, KeyStorageFlags);
    }

    public static void WriteFullchainPem(
        X509Certificate2 leaf, IReadOnlyList<X509Certificate2> intermediates, string certificatePath, string keyPath)
    {
        var builder = new StringBuilder(leaf.ExportCertificatePem());
        foreach (var intermediate in intermediates)
            builder.Append('\n').Append(intermediate.ExportCertificatePem());
        File.WriteAllText(certificatePath, builder.ToString());
        using var rsa = leaf.GetRSAPrivateKey()!;
        File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
    }

    public static void ExportPfx(
        X509Certificate2 leaf, IReadOnlyList<X509Certificate2> intermediates, string password, string path)
    {
        var collection = new X509Certificate2Collection(leaf);
        foreach (var intermediate in intermediates) collection.Add(intermediate);
        File.WriteAllBytes(path, collection.Export(X509ContentType.Pkcs12, password));
    }

    // 用 OpenSSL/Python 校验服务端实际发送的证书链：只给根证书，缺少中间证书时握手失败。
    public static async Task<(bool Ok, string Output)> VerifyTlsChainAsync(
        int port, string rootCertificatePath, string host = "localhost")
    {
        var openssl = FindExecutable("openssl", "version",
            OperatingSystem.IsWindows()
                ? [
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "usr", "bin", "openssl.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "mingw64", "bin", "openssl.exe"),
                ]
                : ["/usr/bin/openssl", "/usr/local/bin/openssl", "/opt/homebrew/bin/openssl", "/opt/local/bin/openssl"]);
        if (openssl is not null)
        {
            var info = new ProcessStartInfo
            {
                FileName = openssl,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in new[]
                     {
                         "s_client", "-connect", $"127.0.0.1:{port}", "-servername", host,
                         "-CAfile", rootCertificatePath, "-verify_return_error", "-showcerts",
                     })
                info.ArgumentList.Add(argument);
            using var process = Process.Start(info)!;
            process.StandardInput.Close();
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (false, "openssl TLS probe timed out");
            }

            var output = await outputTask;
            var error = await errorTask;
            return (process.ExitCode == 0, output + error);
        }

        var python = FindExecutable("python3.11", "--version", ["python3", "python"]);
        if (python is not null)
            return await VerifyTlsChainWithPythonAsync(python, port, rootCertificatePath, host);

        Assert.Inconclusive("No openssl or python interpreter is available for the TLS chain probe.");
        return (false, "");
    }

    private static async Task<(bool Ok, string Output)> VerifyTlsChainWithPythonAsync(
        string python, int port, string rootCertificatePath, string host)
    {
        var scriptPath = TestPaths.CreateFile("veloxdev-tls-probe", ".py");
        const string script = """
import socket, ssl, sys
port = int(sys.argv[1])
cafile = sys.argv[2]
host = sys.argv[3]
ctx = ssl.create_default_context(cafile=cafile)
ctx.check_hostname = True
with socket.create_connection(("127.0.0.1", port), timeout=10) as sock:
    with ctx.wrap_socket(sock, server_hostname=host) as ss:
        cert = ss.getpeercert()
        subject = dict(x[0] for x in cert["subject"])
        print("OK", subject.get("commonName", ""), ss.version())
""";
        File.WriteAllText(scriptPath, script);
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = python,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add(scriptPath);
            info.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add(rootCertificatePath);
            info.ArgumentList.Add(host);
            using var process = Process.Start(info)!;
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (false, "python TLS probe timed out");
            }

            var output = await outputTask;
            var error = await errorTask;
            return (process.ExitCode == 0, output + error);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }

    private static string? FindExecutable(string name, string probeArgument, IReadOnlyList<string> alternates)
    {
        var candidates = new List<string> { name };
        foreach (var alternate in alternates) candidates.Add(alternate);
        foreach (var candidate in candidates)
        {
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(candidate, probeArgument)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                });
                if (probe is not null && probe.WaitForExit(5000) && probe.ExitCode == 0) return candidate;
            }
            catch { /* try the next candidate */ }
        }

        return null;
    }

    public static void WritePemPair(X509Certificate2 certificate, string certificatePath, string keyPath)
    {
        File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
        using var rsa = certificate.GetRSAPrivateKey()!;
        File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
    }

    public static void WriteCertificatePem(X509Certificate2 certificate, string path)
        => File.WriteAllText(path, certificate.ExportCertificatePem());

    public static string ThumbprintSha256(X509Certificate2 certificate)
        => Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();

    public static HttpClientHandler HandlerAccepting(X509Certificate2 expected)
    {
        var expectedThumbprint = ThumbprintSha256(expected);
        return new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant(), expectedThumbprint, StringComparison.Ordinal),
        };
    }

    public static HttpClientHandler HandlerWithClientCertificate(
        X509Certificate2 serverCertificate, X509Certificate2? clientCertificate, string? password = "test")
    {
        var expectedThumbprint = ThumbprintSha256(serverCertificate);
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant(), expectedThumbprint, StringComparison.Ordinal),
        };
        if (clientCertificate is not null)
        {
            var bytes = clientCertificate.Export(X509ContentType.Pkcs12, password);
            handler.ClientCertificates.Add(X509CertificateLoader.LoadPkcs12(bytes, password));
        }

        return handler;
    }

    private static byte[] RandomSerial()
    {
        var serial = new byte[8];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        if (serial[0] == 0) serial[0] = 1;
        return serial;
    }
}

// 最小回环 HTTP/1.1 服务：为 OIDC JWKS 与 OTLP 接收端提供可控响应，并记录收到的请求。
internal sealed class LoopbackJsonServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly Func<string, string, string?> _handler;
    private readonly List<(string Method, string Path, string Body)> _requests = [];
    private readonly object _gate = new();

    public LoopbackJsonServer(Func<string, string, string?> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public IReadOnlyList<(string Method, string Path, string Body)> Requests
    {
        get { lock (_gate) return [.. _requests]; }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                var buffer = new byte[16 * 1024];
                var collected = new List<byte>();
                var headerLength = -1;
                var headerText = "";
                while (headerLength < 0)
                {
                    var read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read <= 0) return;
                    collected.AddRange(buffer.AsSpan(0, read).ToArray());
                    var text = Encoding.ASCII.GetString(collected.ToArray());
                    var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (end >= 0)
                    {
                        headerLength = end + 4;
                        headerText = text[..end];
                    }
                }

                var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var parts = lines[0].Split(' ');
                var method = parts[0];
                var path = parts.Length > 1 ? parts[1] : "/";
                var contentLength = 0;
                foreach (var line in lines.Skip(1))
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(line["Content-Length:".Length..].Trim(), out var parsed))
                        contentLength = parsed;
                }

                while (collected.Count < headerLength + contentLength)
                {
                    var read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read <= 0) break;
                    collected.AddRange(buffer.AsSpan(0, read).ToArray());
                }

                var body = collected.Count > headerLength
                    ? Encoding.UTF8.GetString(collected.GetRange(headerLength, Math.Min(contentLength, collected.Count - headerLength)).ToArray())
                    : "";
                lock (_gate) _requests.Add((method, path, body));

                var responseBody = _handler(method, path);
                var payload = Encoding.UTF8.GetBytes(responseBody ?? "{\"error\":\"not_found\"}");
                var status = responseBody is null ? "404 Not Found" : "200 OK";
                var response = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response, _cts.Token);
                await stream.WriteAsync(payload, _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
        }
        catch { /* test server tolerates disconnects */ }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}

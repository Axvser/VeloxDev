using System.Net;
using System.Net.Sockets;
using ModelContextProtocol.Client;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskRouterPolicyTests
{
    [TestMethod]
    public async Task ReadOnlySurfaceHasNoMutationOrManagementWrites()
    {
        using var workspace = new TempWorkspace();
        var tools = await ListToolsAsync(workspace.Path, "--read-only");
        Assert.IsTrue(tools.Contains("ListTasks"));
        Assert.IsTrue(tools.Contains("ListNodes"));
        Assert.IsFalse(tools.Contains("CreateTask"));
        Assert.IsFalse(tools.Contains("CreateNode"));
        Assert.IsFalse(tools.Contains("SaveArchive"));
        Assert.IsFalse(tools.Contains("DeleteTask"));
    }

    [TestMethod]
    public async Task ExecutionToolsRequireTheHostGrant()
    {
        using var workspace = new TempWorkspace();
        var tools = await ListToolsAsync(workspace.Path);
        Assert.IsFalse(tools.Contains("RunCompiledWorkflow"));
        Assert.IsFalse(tools.Contains("GetNodeResult"));
    }

    [TestMethod]
    public async Task AllowToolNarrowsTheWholeSurface()
    {
        using var workspace = new TempWorkspace();
        var tools = await ListToolsAsync(workspace.Path, "--allow-tool", "ListTasks");
        Assert.AreEqual(1, tools.Count);
        Assert.IsTrue(tools.Contains("ListTasks"));
    }

    [TestMethod]
    public async Task HttpHealthIsPublicAndMetricsNeedsTheToken()
    {
        using var workspace = new TempWorkspace();
        var (cli, cliDirectory) = CliLocation();
        var port = FreePort();
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = cliDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            ArgumentList =
            {
                cli, "mcp", "--workspace", workspace.Path,
                "--http", "--http-port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--http-token", "test-token",
            },
        })!;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var health = await WaitForAsync(client, $"http://127.0.0.1:{port}/health", HttpStatusCode.OK);
            StringAssert.Contains(health, "\"status\":\"ok\"");

            var metricsWithout = await client.GetAsync($"http://127.0.0.1:{port}/metrics");
            Assert.AreEqual(HttpStatusCode.Unauthorized, metricsWithout.StatusCode);

            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"http://127.0.0.1:{port}/metrics");
            request.Headers.Authorization = new("Bearer", "test-token");
            var metrics = await client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, metrics.StatusCode);
        }
        finally
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        }
    }

    [TestMethod]
    public async Task HttpTransportListsAndCallsTools()
    {
        using var workspace = new TempWorkspace();
        var (cli, cliDirectory) = CliLocation();
        var port = FreePort();
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = cliDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            ArgumentList =
            {
                cli, "mcp", "--workspace", workspace.Path,
                "--http", "--http-port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--http-token", "test-token",
            },
        })!;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            await WaitForAsync(http, $"http://127.0.0.1:{port}/health", HttpStatusCode.OK);

            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{port}/"),
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = "Bearer test-token",
                },
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.IsTrue(tools.Any(tool => tool.Name == "ListTasks"));
            Assert.IsTrue(tools.Any(tool => tool.Name == "ListNodes"));

            var created = await client.CallToolAsync(
                "CreateTask",
                new Dictionary<string, object?> { ["description"] = "http task" },
                cancellationToken: timeout.Token);
            var text = string.Join("", created.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(block => block.Text));
            StringAssert.Contains(text, "\"status\"");
        }
        finally
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        }
    }

    private static async Task<HashSet<string>> ListToolsAsync(string workspace, params string[] extra)
    {
        var (cli, cliDirectory) = CliLocation();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [cli, "mcp", "--workspace", workspace, .. extra],
            Name = "veloxdev-policy-test",
            WorkingDirectory = cliDirectory,
            StandardErrorLines = _ => { },
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        return [.. tools.Select(tool => tool.Name)];
    }

    private static async Task<string> WaitForAsync(HttpClient client, string url, HttpStatusCode expected)
    {
        Exception? last = null;
        for (var i = 0; i < 40; i++)
        {
            try
            {
                var response = await client.GetAsync(url);
                if (response.StatusCode == expected)
                    return await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(250);
        }

        throw new InvalidOperationException($"HTTP endpoint did not become ready: {url}", last);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static (string Cli, string Directory) CliLocation()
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

        Assert.IsNotNull(root, "could not locate VeloxDev.slnx");
        var cliDirectory = Path.Combine(root!.FullName, "Src", "Cli", "VeloxDev.Cli", "bin", configuration, "net8.0");
        var cli = Path.Combine(cliDirectory, "veloxdev.dll");
        Assert.IsTrue(File.Exists(cli), $"CLI not built: {cli}");
        return (cli, cliDirectory);
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "veloxdev-router-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}

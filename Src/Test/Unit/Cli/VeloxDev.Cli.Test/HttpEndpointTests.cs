using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace VeloxDev.Cli.Test;

/// <summary>
/// Probes the hardened HTTP surface over a real loopback socket: unauthenticated liveness/readiness, bearer-gated
/// metrics, and a token read from a file. No network access beyond 127.0.0.1 is required.
/// </summary>
[TestClass]
public class HttpEndpointTests
{
    [TestMethod]
    public async Task HealthAndReadyAreOpen_MetricsNeedsTheToken()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var tokenFile = Path.Combine(fixture.Directory, "token.txt");
        File.WriteAllText(tokenFile, Environment.NewLine + "test-token" + Environment.NewLine);

        var port = FreePort();
        var (cli, cliDirectory) = CliLocation();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = cliDirectory,
            },
        };
        process.StartInfo.ArgumentList.Add(cli);
        process.StartInfo.ArgumentList.Add("mcp");
        process.StartInfo.ArgumentList.Add("--archive");
        process.StartInfo.ArgumentList.Add(archive);
        process.StartInfo.ArgumentList.Add("--http");
        process.StartInfo.ArgumentList.Add("--http-host");
        process.StartInfo.ArgumentList.Add("127.0.0.1");
        process.StartInfo.ArgumentList.Add("--http-port");
        process.StartInfo.ArgumentList.Add(port.ToString());
        process.StartInfo.ArgumentList.Add("--http-token-file");
        process.StartInfo.ArgumentList.Add(tokenFile);
        process.StartInfo.ArgumentList.Add("--http-rate-limit");
        process.StartInfo.ArgumentList.Add("0");

        Assert.IsTrue(process.Start(), "the HTTP server did not start");
        var stderr = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();

        using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(5),
        };

        try
        {
            await WaitUntilUpAsync(http, process);

            var health = await http.GetAsync("/health");
            Assert.AreEqual(HttpStatusCode.OK, health.StatusCode);
            StringAssert.Contains(await health.Content.ReadAsStringAsync(), "\"status\":\"ok\"");

            var ready = await http.GetAsync("/ready");
            Assert.AreEqual(HttpStatusCode.OK, ready.StatusCode);

            var unauthenticated = await http.GetAsync("/metrics");
            Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

            using var wrong = new HttpRequestMessage(HttpMethod.Get, "/metrics");
            wrong.Headers.Add("Authorization", "Bearer wrong");
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await http.SendAsync(wrong)).StatusCode);

            using var authorized = new HttpRequestMessage(HttpMethod.Get, "/metrics");
            authorized.Headers.Add("Authorization", "Bearer test-token");
            var metrics = await http.SendAsync(authorized);
            Assert.AreEqual(HttpStatusCode.OK, metrics.StatusCode);
            StringAssert.Contains(await metrics.Content.ReadAsStringAsync(), "veloxdev_tool_calls_total");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }

            _ = await stderr;
        }
    }

    private static async Task WaitUntilUpAsync(HttpClient http, Process process)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
                Assert.Fail($"the HTTP server exited with code {process.ExitCode}");

            try
            {
                var response = await http.GetAsync("/health");
                if (response.StatusCode == HttpStatusCode.OK) return;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(200);
        }

        Assert.Fail("the HTTP server did not answer /health in time: " + last?.Message);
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

        var root = testDirectory;
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "VeloxDev.slnx")))
            root = root.Parent;

        Assert.IsNotNull(root, "could not locate VeloxDev.slnx above " + AppContext.BaseDirectory);
        var cliDirectory = Path.Combine(root!.FullName, "Src", "Cli", "VeloxDev.Cli", "bin", configuration, "net8.0");
        var cli = Path.Combine(cliDirectory, "veloxdev.dll");
        Assert.IsTrue(File.Exists(cli), $"The CLI was not built at its own output: {cli}");
        return (cli, cliDirectory);
    }
}

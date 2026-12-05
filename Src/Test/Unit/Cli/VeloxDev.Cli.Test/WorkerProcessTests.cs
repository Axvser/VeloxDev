using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace VeloxDev.Cli.Test;

[TestClass]
[DoNotParallelize]
public sealed class WorkerProcessTests
{
    [TestMethod]
    public async Task WorkerRejectsTheWrongControlToken()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        await using var process = await StartWorkerAsync(path, "expected");

        using var client = new TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, process.Port);
        await using var stream = client.GetStream();
        await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Op = "auth", Token = "wrong" }, CancellationToken.None);
        var response = await WorkerProtocol.ReadAsync(stream, CancellationToken.None);
        Assert.IsNotNull(response);
        Assert.IsFalse(response.Ok);
        Assert.AreEqual("unauthorized", response.Error);
    }

    [TestMethod]
    public async Task ClosingTheParentDisconnectsTheWorker()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        await using var process = await StartWorkerAsync(path, "expected");

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(System.Net.IPAddress.Loopback, process.Port);
            await using var stream = client.GetStream();
            await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Op = "auth", Token = "expected" }, CancellationToken.None);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.Process.WaitForExitAsync(timeout.Token);
        Assert.AreEqual(0, process.Process.ExitCode);
    }

    private static async Task<WorkerProcess> StartWorkerAsync(string archive, string token)
    {
        var cli = typeof(WorkerControlClient).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(cli) ?? AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(cli);
        start.ArgumentList.Add("worker");
        start.ArgumentList.Add("--archive");
        start.ArgumentList.Add(archive);
        start.ArgumentList.Add("--control-token");
        start.ArgumentList.Add(token);
        var process = Process.Start(start) ?? throw new InvalidOperationException("worker did not start");
        process.StandardInput.Close();
        var line = await process.StandardOutput.ReadLineAsync();
        Assert.IsNotNull(line);
        var ready = JsonSerializer.Deserialize<WorkerFrame>(line, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.IsNotNull(ready);
        Assert.AreEqual("ready", ready.Event);
        Assert.IsNotNull(ready.Port);
        return new WorkerProcess(process, ready.Port.Value);
    }

    private sealed class WorkerProcess(Process process, int port) : IAsyncDisposable
    {
        public Process Process { get; } = process;
        public int Port { get; } = port;

        public async ValueTask DisposeAsync()
        {
            if (!Process.HasExited)
            {
                try { Process.Kill(entireProcessTree: true); } catch { }
                try { await Process.WaitForExitAsync(); } catch { }
            }
            Process.Dispose();
        }
    }
}

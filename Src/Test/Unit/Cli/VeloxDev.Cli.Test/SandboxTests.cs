using VeloxDev.Cli.Sandbox;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class SandboxTests
{
    [TestMethod]
    public async Task WindowsJobObjectKillsTheTreeOnDispose()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows Job Object test");
        using var directory = new TempDirectory();
        var request = Request(directory.Path, "cmd.exe", ["/c", "ping", "-n", "30", "127.0.0.1"]);
        var sandbox = SandboxFactory.Create(SandboxKind.WindowsJob);
        var started = await sandbox.StartAsync(request, CancellationToken.None);
        var pid = started.Process.Id;
        try
        {
            Assert.AreEqual(SandboxKind.WindowsJob, started.Kind);
            Assert.IsFalse(started.Process.HasExited);
        }
        finally
        {
            await started.DisposeAsync();
        }

        Assert.IsTrue(WaitForExit(pid, TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public async Task BestEffortStartsAndDisposes()
    {
        using var directory = new TempDirectory();
        var (shell, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "exit", "0" })
            : ("/bin/sh", new[] { "-c", "exit 0" });
        var request = Request(directory.Path, shell, arguments);
        var sandbox = SandboxFactory.Create(SandboxKind.BestEffort);
        var started = await sandbox.StartAsync(request, CancellationToken.None);
        var pid = started.Process.Id;
        await started.DisposeAsync();
        Assert.IsTrue(WaitForExit(pid, TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public void FactoryDetectsAWindowsBackend()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows backend detection");
        Assert.AreEqual(SandboxKind.WindowsJob, SandboxFactory.Detect());
        Assert.IsInstanceOfType(SandboxFactory.Create(SandboxKind.Auto), typeof(WindowsJobObjectSandbox));
    }

    private static bool WaitForExit(int pid, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                if (process.HasExited) return true;
            }
            catch (ArgumentException)
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    private static WorkerStartRequest Request(
        string workingDirectory, string executable, IReadOnlyList<string> arguments)
        => new(
            executable,
            arguments,
            [],
            workingDirectory,
            workingDirectory,
            new Dictionary<string, string?>(),
            new ResourceLimits(MemoryMb: 256, MaxProcesses: 16),
            0,
            0,
            "token");

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                TestPaths.Temp, "veloxdev-sandbox-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}

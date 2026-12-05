using System.Diagnostics;

namespace VeloxDev.Cli.Test;

/// <summary>Result caps, worker memory, the cross-process save lock and workspace link resolution.</summary>
[TestClass]
public class ReliabilityTests
{
    private static CliOptions Options(string archive, params string[] extra)
        => CliOptions.Parse(["mcp", "--archive", archive, .. extra]);

    [TestMethod]
    public void ParsesTheReliabilityOptions()
    {
        var options = CliOptions.Parse([
            "mcp", "--archive", "a.json",
            "--max-result-chars", "128", "--worker-max-memory-mb", "256", "--save-lock-timeout-ms", "0",
        ]);

        Assert.AreEqual(128, options.MaxResultChars);
        Assert.AreEqual(256, options.WorkerMaxMemoryMb);
        Assert.AreEqual(0, options.SaveLockTimeoutMs);

        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--max-result-chars", "-1"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--worker-max-memory-mb", "0"]));
        Assert.ThrowsExactly<CliUsageException>(() => CliOptions.Parse(
            ["mcp", "--archive", "a.json", "--save-lock-timeout-ms", "-1"]));
    }

    [TestMethod]
    public void WorkerMemoryLimitIsWrittenAsHexBytes()
    {
        var start = new ProcessStartInfo();
        WorkerEnvironment.Apply(start, 256);
        Assert.AreEqual(
            ((long)256 * 1024 * 1024).ToString("X"),
            start.Environment["DOTNET_GCHeapHardLimit"]);

        var unlimited = new ProcessStartInfo();
        WorkerEnvironment.Apply(unlimited, null);
        Assert.IsFalse(unlimited.Environment.ContainsKey("DOTNET_GCHeapHardLimit"));
    }

    [TestMethod]
    public async Task SaveArchiveRefusesAConcurrentLockAndRecovers()
    {
        using var fixture = new TestArchive();
        var archive = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var lockPath = archive + ".lock";

        using (var held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await using var blockedHost = WorkflowSessionHost.Create(
                Options(archive, "--save-lock-timeout-ms", "0"));
            var blocked = new ArchiveTools(blockedHost).SaveArchive();
            StringAssert.Contains(blocked, "locked by another process");
        }

        await using var host = WorkflowSessionHost.Create(Options(archive, "--save-lock-timeout-ms", "1000"));
        var saved = new ArchiveTools(host).SaveArchive();
        StringAssert.Contains(saved, "\"status\":\"ok\"");
        Assert.IsFalse(File.Exists(lockPath), "the save lock must be released");
    }

    [TestMethod]
    public void WorkspaceRejectsAPathThroughAnEscapingLink()
    {
        var root = Path.Combine(Path.GetTempPath(), "veloxdev-workspace-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "ws");
        var outside = Path.Combine(root, "outside");
        var inside = Path.Combine(workspace, "real");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(inside);

        try
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(workspace, "escape"), outside);
                Directory.CreateSymbolicLink(Path.Combine(workspace, "alias"), inside);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Assert.Inconclusive("symbolic links are not available here: " + ex.Message);
            }

            Assert.ThrowsExactly<InvalidOperationException>(() =>
                WorkspaceRule.Ensure(workspace, Path.Combine(workspace, "escape", "secret.json"), "Archive"));

            // A not-yet-existing file below the escaping link is still outside once the link is resolved.
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                WorkspaceRule.Ensure(workspace, Path.Combine(workspace, "escape", "new", "file.json"), "Archive"));

            // A link that stays inside the workspace is accepted.
            WorkspaceRule.Ensure(workspace, Path.Combine(workspace, "alias", "nested.json"), "Archive");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }
}

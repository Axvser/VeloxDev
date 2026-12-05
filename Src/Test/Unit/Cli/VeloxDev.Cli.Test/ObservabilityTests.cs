using System.Text.Json;
using Microsoft.Extensions.AI;

namespace VeloxDev.Cli.Test;

/// <summary>Metrics exposure, the audit file, and the log options' parsing.</summary>
[TestClass]
public class ObservabilityTests
{
    private static CliOptions Options(string archive, params string[] extra)
        => CliOptions.Parse(["mcp", "--archive", archive, .. extra]);

    private static string CapabilityTools(WorkflowSession session, WorkflowSessionHost host)
        => session.DescribeCapabilities(host);

    [TestMethod]
    public async Task MetricsAreOptInForStdioAndOnForHttp()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        await using var plain = WorkflowSessionHost.Create(Options(path));
        Assert.IsFalse(plain.MetricsEnabled);
        using (var document = JsonDocument.Parse(CapabilityTools(plain.Current, plain)))
        {
            var tools = document.RootElement.GetProperty("tools").EnumerateArray()
                .Select(item => item.GetString()).ToArray();
            Assert.IsFalse(tools.Contains("GetMetrics"), "stdio must not expose metrics unless asked");
        }

        await using var enabled = WorkflowSessionHost.Create(Options(path, "--metrics"));
        Assert.IsTrue(enabled.MetricsEnabled);
        using (var document = JsonDocument.Parse(CapabilityTools(enabled.Current, enabled)))
        {
            var tools = document.RootElement.GetProperty("tools").EnumerateArray()
                .Select(item => item.GetString()).ToArray();
            Assert.IsTrue(tools.Contains("GetMetrics"));
        }

        await using var http = WorkflowSessionHost.Create(
            Options(path, "--http", "--http-token", "secret"));
        Assert.IsTrue(http.MetricsEnabled, "HTTP mode enables metrics automatically");
        await Task.CompletedTask;
    }

    [TestMethod]
    public async Task GetMetricsReportsPerToolCounts()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        await using var host = WorkflowSessionHost.Create(Options(path, "--metrics"));
        await host.InvokeToolAsync("ListNodes", new AIFunctionArguments(), true, CancellationToken.None);
        await host.InvokeToolAsync("ListNodes", new AIFunctionArguments(), true, CancellationToken.None);

        var metrics = new MetricsTools(host).GetMetrics();
        using var document = JsonDocument.Parse(metrics);
        var listNodes = document.RootElement.GetProperty("tools").EnumerateArray()
            .First(tool => tool.GetProperty("name").GetString() == "ListNodes");
        Assert.AreEqual(2, listNodes.GetProperty("count").GetInt32());
        Assert.AreEqual(0, listNodes.GetProperty("failures").GetInt32());
        Assert.IsTrue(listNodes.GetProperty("durationMs").GetDouble() >= 0);

        var runs = document.RootElement.GetProperty("runs");
        Assert.AreEqual(0, runs.GetProperty("active").GetInt32());
        Assert.AreEqual(0, runs.GetProperty("started").GetInt32());
    }

    [TestMethod]
    public async Task InProcessExecutionUpdatesTheRunCounters()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));

        await using var host = WorkflowSessionHost.Create(
            Options(path, "--metrics", "--allow-execution", "--in-process-execution"));

        await host.InvokeToolAsync(
            "RunCompiledWorkflow",
            new AIFunctionArguments { ["startNodeIndex"] = 0 },
            readOnly: false,
            CancellationToken.None);

        using var document = JsonDocument.Parse(new MetricsTools(host).GetMetrics());
        var runs = document.RootElement.GetProperty("runs");
        Assert.AreEqual(1, runs.GetProperty("started").GetInt32());
        Assert.AreEqual(1, runs.GetProperty("completed").GetInt32());
        Assert.AreEqual(0, runs.GetProperty("active").GetInt32());
    }

    [TestMethod]
    public async Task AuditFileReceivesOneJsonLinePerToolCall()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var audit = Path.Combine(fixture.Directory, "audit.jsonl");

        await using var host = WorkflowSessionHost.Create(Options(path, "--audit-file", audit));
        await host.InvokeToolAsync("ListNodes", new AIFunctionArguments(), true, CancellationToken.None);
        await host.InvokeToolAsync("GetWorkflowSummary", new AIFunctionArguments(), true, CancellationToken.None);

        var lines = File.ReadAllLines(audit);
        Assert.AreEqual(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.AreEqual("ListNodes", first.RootElement.GetProperty("tool").GetString());
        Assert.IsTrue(first.RootElement.GetProperty("ok").GetBoolean());
        using var second = JsonDocument.Parse(lines[1]);
        Assert.AreEqual("GetWorkflowSummary", second.RootElement.GetProperty("tool").GetString());
    }

    [TestMethod]
    public void AuditFileMustStayInsideTheWorkspace()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var outside = Path.Combine(fixture.Directory, "..", $"audit-{Guid.NewGuid():N}.jsonl");

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            WorkflowSessionHost.Create(Options(path, "--workspace", fixture.Directory, "--audit-file", outside)));
    }
}

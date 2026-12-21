using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Demo.Workflow;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.Test.Examples;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// The handle registry and the payload paging that were added so a production session can hold a run and read its
/// result without either leaking the handle or pasting an arbitrarily large payload into the conversation.
/// <para>
/// <c>ListCompiledRuns</c> is deliberately used to wait for the end: unlike <c>GetCompiledRunStatus</c> it does
/// not retire a finished handle (and even <c>GetCompiledRunStatus</c> now retires only once the final data chunk
/// has been delivered), so these tests observe the registry itself rather than the retirement path.
/// </para>
/// </summary>
[TestClass]
public class CompiledRunHandleCoverageTests
{
    private readonly List<string> _scratch = [];
    private readonly List<WorkflowDemoSession> _sessions = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var session in _sessions) session.Dispose();
        _sessions.Clear();
        foreach (var directory in _scratch)
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        _scratch.Clear();
    }

    private string Scratch()
    {
        var directory = Path.Combine(TestPaths.Temp, $"veloxdev-runs-{Guid.NewGuid():N}");
        _scratch.Add(directory);
        return directory;
    }

    private WorkflowDemoSession Session(TimeSpan? perCall = null)
    {
        var session = HeadlessDemo.Create(Scratch());
        _sessions.Add(session);
        foreach (var node in session.Tree.Nodes.OfType<PythonScriptNodeViewModel>())
            node.SetHelper(new StubPythonHelper { PerCallDelay = perCall ?? TimeSpan.Zero });
        return session;
    }

    private static int ControllerIndex(WorkflowDemoSession session)
        => session.Tree.Nodes.ToList().FindIndex(n => n is ControllerViewModel);

    private static string Start(WorkflowAgentScope scope, int startNodeIndex)
    {
        var started = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "StartCompiledWorkflow",
            ("startNodeIndex", startNodeIndex)));
        Assert.AreEqual("ok", started["status"]?.Value<string>(), started.ToString());
        return started["handle"]!.Value<string>()!;
    }

    private static JObject Runs(WorkflowAgentScope scope)
        => JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ListCompiledRuns"));

    /// <summary>Waits through <c>ListCompiledRuns</c> so a finished handle is still registered when it returns.</summary>
    private static async Task<JObject> WaitForFinishedHandleAsync(WorkflowAgentScope scope, string handle, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        JObject last = Runs(scope);
        while (DateTime.UtcNow < deadline)
        {
            last = Runs(scope);
            var row = (last["runs"] as JArray)!
                .FirstOrDefault(r => string.Equals(r["handle"]?.Value<string>(), handle, StringComparison.OrdinalIgnoreCase));
            if (row?["isRunning"]?.Value<bool>() == false) return last;
            await Task.Delay(25);
        }

        Assert.Fail($"handle '{handle}' did not finish within {seconds}s; last list: {last}");
        return last;
    }

    [TestMethod]
    public async Task ListCompiledRuns_SeesAStartedRun_AndClearFinishedRuns_RetiresIt()
    {
        var session = Session();
        var scope = session.Tree.AsAgentScope().ConfigureAllowNodeExecution(true);
        var handle = Start(scope, ControllerIndex(session));

        var finished = await WaitForFinishedHandleAsync(scope, handle);
        Assert.AreEqual(1, finished["count"]?.Value<int>());
        var row = (finished["runs"] as JArray)![0];
        Assert.AreEqual(handle, row["handle"]?.Value<string>());
        Assert.AreEqual(false, row["isRunning"]?.Value<bool>());

        var cleared = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ClearFinishedRuns"));
        Assert.AreEqual("ok", cleared["status"]?.Value<string>(), cleared.ToString());
        StringAssert.Contains(cleared["message"]?.Value<string>() ?? string.Empty, "Cleared 1");

        Assert.AreEqual(0, Runs(scope)["count"]?.Value<int>(), "a retired handle must be gone from the next list");
    }

    [TestMethod]
    public async Task ClearFinishedRuns_LeavesARunningHandleAlone()
    {
        var session = Session(TimeSpan.FromSeconds(2));
        var scope = session.Tree.AsAgentScope().ConfigureAllowNodeExecution(true);
        var handle = Start(scope, ControllerIndex(session));

        var running = Runs(scope);
        var row = (running["runs"] as JArray)!.FirstOrDefault(r =>
            string.Equals(r["handle"]?.Value<string>(), handle, StringComparison.OrdinalIgnoreCase));
        Assert.IsNotNull(row, "the freshly started run must be listed");
        Assert.AreEqual(true, row!["isRunning"]?.Value<bool>());

        var cleared = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ClearFinishedRuns"));
        StringAssert.Contains(cleared["message"]?.Value<string>() ?? string.Empty, "Cleared 0");
        Assert.AreEqual(1, Runs(scope)["count"]?.Value<int>(), "a running handle is not retired");

        var stopped = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "StopCompiledRun", ("handle", handle)));
        Assert.AreEqual("ok", stopped["status"]?.Value<string>(), stopped.ToString());
        await Task.Delay(100);
    }

    /// <summary>Stand-in for the ticker: it puts a payload of the host's choosing into the run's data.</summary>
    private sealed class FixedTimerHelper(object payload) : TimerHelper
    {
        public override Task<object?> ReceiveAsync(ITaskContext ctx, CancellationToken ct)
            => Task.FromResult<object?>(payload);
    }

    private async Task<(WorkflowAgentScope Scope, string Handle)> FinishedRunWithPayloadAsync(string payload)
    {
        var session = Session();
        session.Tree.Nodes.OfType<TimerNodeViewModel>().Single().SetHelper(new FixedTimerHelper(payload));
        foreach (var node in session.Tree.Nodes.OfType<PythonScriptNodeViewModel>())
            node.SetHelper(new StubPythonHelper { CancelAtInvocation = 1 });

        var scope = session.Tree.AsAgentScope().ConfigureAllowNodeExecution(true);
        var handle = Start(scope, ControllerIndex(session));
        await WaitForFinishedHandleAsync(scope, handle);
        return (scope, handle);
    }

    private static (JObject Envelope, JObject Data) StatusPage(
        WorkflowAgentScope scope, string handle, int maxDataChars, int dataOffset)
    {
        var envelope = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "GetCompiledRunStatus",
            ("handle", handle), ("maxDataChars", maxDataChars), ("dataOffset", dataOffset)));
        Assert.AreEqual("ok", envelope["status"]?.Value<string>(), envelope.ToString());
        return (envelope, (JObject)envelope["data"]!);
    }

    private static void AssertHandleListed(WorkflowAgentScope scope, string handle, string because)
    {
        var runs = (Runs(scope)["runs"] as JArray)!;
        Assert.IsTrue(
            runs.Any(r => string.Equals(r["handle"]?.Value<string>(), handle, StringComparison.OrdinalIgnoreCase)),
            because + ": " + Runs(scope));
    }

    [TestMethod]
    public async Task GetCompiledRunStatus_PagesAndRebuildsTheFinalPayload()
    {
        var payload = new string('x', 400);
        var (scope, handle) = await FinishedRunWithPayloadAsync(payload);

        var (firstEnvelope, first) = StatusPage(scope, handle, maxDataChars: 64, dataOffset: 0);
        Assert.AreEqual("truncated", first["status"]?.Value<string>(), firstEnvelope.ToString());
        Assert.AreEqual(0, first["dataOffset"]?.Value<int>());
        Assert.AreEqual(64, first["maxChars"]?.Value<int>());
        Assert.AreEqual(payload.Length + 2, first["totalLength"]?.Value<int>(),
            "the canonical JSON text includes the quotes");
        Assert.AreEqual(64, (first["chunk"]?.Value<string>() ?? string.Empty).Length);
        Assert.AreEqual(64, first["nextOffset"]?.Value<int>());
        Assert.AreEqual(16, (first["hash"]?.Value<string>() ?? string.Empty).Length);

        var rebuilt = new StringBuilder(first["chunk"]!.Value<string>());
        var next = first["nextOffset"];
        while (next?.Type != JTokenType.Null)
        {
            var (_, page) = StatusPage(scope, handle, maxDataChars: 64, dataOffset: next!.Value<int>());
            Assert.AreEqual(next!.Value<int>(), page["dataOffset"]?.Value<int>());
            rebuilt.Append(page["chunk"]?.Value<string>());
            next = page["nextOffset"];
        }

        Assert.AreEqual(payload.Length + 2, rebuilt.Length);
        Assert.AreEqual(payload, JToken.Parse(rebuilt.ToString()).Value<string>(),
            "concatenating the chunks in order rebuilds the canonical payload exactly");
    }

    [TestMethod]
    public async Task GetCompiledRunStatus_KeepsAFinishedHandleUntilItsFinalChunk()
    {
        var (scope, handle) = await FinishedRunWithPayloadAsync(new string('y', 300));

        var (_, current) = StatusPage(scope, handle, maxDataChars: 100, dataOffset: 0);
        Assert.IsNotNull(current["nextOffset"], "the first page is not the last");
        AssertHandleListed(scope, handle, "a half-read payload keeps the handle");

        var pages = 1;
        while (current["nextOffset"]!.Type != JTokenType.Null)
        {
            var offset = current["nextOffset"]!.Value<int>();
            (_, current) = StatusPage(scope, handle, maxDataChars: 100, dataOffset: offset);
            pages++;
            if (current["nextOffset"]!.Type != JTokenType.Null)
                AssertHandleListed(scope, handle, "the handle survives every non-final page");
        }

        Assert.IsTrue(pages > 1, "this payload must need more than one page");
        var after = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "GetCompiledRunStatus", ("handle", handle)));
        Assert.AreEqual("error", after["status"]?.Value<string>(),
            "after the final data chunk the handle is retired: " + after);
    }

    [TestMethod]
    public async Task GetCompiledRunStatus_WithMaxDataCharsZero_ReturnsTheWholePayload()
    {
        var payload = new string('z', 400);
        var (scope, handle) = await FinishedRunWithPayloadAsync(payload);

        var status = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "GetCompiledRunStatus",
            ("handle", handle), ("maxDataChars", 0)));
        Assert.AreEqual("ok", status["status"]?.Value<string>(), status.ToString());
        Assert.AreEqual(JTokenType.String, status["data"]?.Type,
            "0 means no cap, so the original payload shape is preserved");
        Assert.AreEqual(payload, status["data"]?.Value<string>());

        var after = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "GetCompiledRunStatus", ("handle", handle)));
        Assert.AreEqual("error", after["status"]?.Value<string>(),
            "the whole payload was delivered, so the handle retires");
    }

    [TestMethod]
    public async Task GetCompiledRunStatus_OffsetPastTheEnd_ReturnsAnEmptyFinalChunk()
    {
        var (scope, handle) = await FinishedRunWithPayloadAsync(new string('q', 50));

        var (_, data) = StatusPage(scope, handle, maxDataChars: 16, dataOffset: 100000);
        Assert.AreEqual("truncated", data["status"]?.Value<string>());
        Assert.AreEqual(string.Empty, data["chunk"]?.Value<string>());
        Assert.AreEqual(JTokenType.Null, data["nextOffset"]!.Type);
        Assert.AreEqual(100000, data["dataOffset"]?.Value<int>());
    }

    [TestMethod]
    public async Task GetCompiledRunStatus_RejectsANegativeOffset()
    {
        var (scope, handle) = await FinishedRunWithPayloadAsync("small");

        var answer = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "GetCompiledRunStatus",
            ("handle", handle), ("dataOffset", -1)));
        Assert.AreEqual("error", answer["status"]?.Value<string>(), answer.ToString());
        StringAssert.Contains(answer["message"]?.Value<string>() ?? string.Empty, "dataOffset");
    }
}

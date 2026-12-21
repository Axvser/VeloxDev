using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// Paged reads of one large component value. The state snapshot and GetNodeDetail report a big scalar as a
/// fingerprint; ReadComponentProperty is the only way to get its text back, and it must agree with that
/// fingerprint so chunks from two versions cannot be mixed.
/// </summary>
[TestClass]
public class ComponentPropertyPagingTests
{
    private static string IdOf(object component) => ((IRuntimeIdentifiable)component).RuntimeId;

    private static string Invoke(WorkflowAgentScope scope, string toolName, params (string Name, object? Value)[] args)
        => WorkflowToolInvoker.Invoke(scope, toolName, args);

    private static WorkflowAgentScope PythonScope(string script, out PythonScriptNodeViewModel node)
    {
        var tree = new TreeDefaultViewModel();
        node = new PythonScriptNodeViewModel { Title = "Parse", Script = script };
        tree.GetHelper().CreateNode(node);
        return new WorkflowAgentScope(tree);
    }

    private static JObject Read(
        WorkflowAgentScope scope, string id, string property, int offset = 0, int maxChars = 8192,
        string? expectedHash = null)
    {
        var args = new List<(string Name, object? Value)>
        {
            ("runtimeId", id), ("propertyName", property), ("offset", offset), ("maxChars", maxChars),
        };
        if (expectedHash is not null) args.Add(("expectedHash", expectedHash));
        return JObject.Parse(Invoke(scope, "ReadComponentProperty", args.ToArray()));
    }

    [TestMethod]
    public void LargeString_RebuildsExactlyFromChunks()
    {
        var script = string.Concat(Enumerable.Range(0, 400).Select(i => (char)('a' + i % 26)));
        var scope = PythonScope(script, out var node);
        var id = IdOf(node);

        var builder = new StringBuilder();
        var offset = 0;
        string? hash = null;
        var chunks = 0;

        while (true)
        {
            var reply = Read(scope, id, "Script", offset, maxChars: 137, expectedHash: hash);
            Assert.AreEqual("ok", reply["status"]?.Value<string>(), reply.ToString());
            Assert.AreEqual(script.Length, reply["totalLength"]?.Value<int>());
            Assert.AreEqual(id, reply["id"]?.Value<string>());
            Assert.AreEqual("Script", reply["property"]?.Value<string>());
            Assert.AreEqual(offset, reply["offset"]?.Value<int>());

            var chunk = reply["chunk"]!.Value<string>()!;
            Assert.IsTrue(chunk.Length <= 137, "no chunk may exceed maxChars");

            hash ??= reply["hash"]?.Value<string>();
            Assert.AreEqual(hash, reply["hash"]?.Value<string>(), "every chunk names the same whole-value hash");
            Assert.IsNotNull(hash);
            StringAssert.Matches(hash, new Regex("^[0-9a-f]{16}$"));
            builder.Append(chunk);
            chunks++;

            if (reply["nextOffset"]!.Type == JTokenType.Null)
                break;

            offset = reply["nextOffset"]!.Value<int>();
            Assert.IsGreaterThan(0, offset, "nextOffset must advance");
            Assert.IsTrue(offset <= script.Length, "nextOffset must stay inside the value");
        }

        Assert.IsGreaterThan(1, chunks, "a 400-character value must need more than one 137-character chunk");
        Assert.AreEqual(script, builder.ToString(), "concatenating the chunks in order must rebuild the value exactly");
    }

    [TestMethod]
    public void OffsetAtTheBoundary_AndPastIt_ReturnAnEmptyFinalChunk()
    {
        var scope = PythonScope(new string('z', 100), out var node);
        var id = IdOf(node);

        var last = Read(scope, id, "Script", offset: 99, maxChars: 137);
        Assert.AreEqual("ok", last["status"]?.Value<string>());
        Assert.AreEqual("z", last["chunk"]?.Value<string>());
        Assert.AreEqual(JTokenType.Null, last["nextOffset"]!.Type, "the final chunk has no next offset");

        var atEnd = Read(scope, id, "Script", offset: 100, maxChars: 137);
        Assert.AreEqual("ok", atEnd["status"]?.Value<string>());
        Assert.AreEqual(string.Empty, atEnd["chunk"]?.Value<string>());
        Assert.AreEqual(100, atEnd["totalLength"]?.Value<int>());
        Assert.AreEqual(JTokenType.Null, atEnd["nextOffset"]!.Type);

        var pastEnd = Read(scope, id, "Script", offset: 500, maxChars: 137);
        Assert.AreEqual("ok", pastEnd["status"]?.Value<string>());
        Assert.AreEqual(string.Empty, pastEnd["chunk"]?.Value<string>());
        Assert.AreEqual(JTokenType.Null, pastEnd["nextOffset"]!.Type);
    }

    [TestMethod]
    public void InvalidOffsetAndMaxChars_AreRejected()
    {
        var scope = PythonScope("abc", out var node);
        var id = IdOf(node);

        var negativeOffset = Read(scope, id, "Script", offset: -1);
        Assert.AreEqual("error", negativeOffset["status"]?.Value<string>());
        StringAssert.Contains(negativeOffset["message"]?.Value<string>() ?? string.Empty, "offset");

        var zeroMax = Read(scope, id, "Script", maxChars: 0);
        Assert.AreEqual("error", zeroMax["status"]?.Value<string>());
        StringAssert.Contains(zeroMax["message"]?.Value<string>() ?? string.Empty, "maxChars");

        var overCap = Read(scope, id, "Script", maxChars: 65537);
        Assert.AreEqual("error", overCap["status"]?.Value<string>());
        StringAssert.Contains(overCap["message"]?.Value<string>() ?? string.Empty, "65536");

        var atCap = Read(scope, id, "Script", maxChars: 65536);
        Assert.AreEqual("ok", atCap["status"]?.Value<string>(), "64 KiB itself is allowed");
    }

    [TestMethod]
    public void UnknownId_NonScalarAndAbsentProperties_ReturnClearErrors()
    {
        var tree = new TreeDefaultViewModel();
        var node = new TimerNodeViewModel();
        tree.GetHelper().CreateNode(node);
        var scope = new WorkflowAgentScope(tree);
        var id = IdOf(node);

        var unknown = Read(scope, "not-a-runtime-id", "Title");
        Assert.AreEqual("error", unknown["status"]?.Value<string>());
        StringAssert.Contains(unknown["message"]?.Value<string>() ?? string.Empty, "not found");

        var nonScalar = Read(scope, id, "InputSlot");
        Assert.AreEqual("error", nonScalar["status"]?.Value<string>());
        StringAssert.Contains(nonScalar["message"]?.Value<string>() ?? string.Empty, "not a scalar");

        var absent = Read(scope, id, "NoSuchProperty");
        Assert.AreEqual("error", absent["status"]?.Value<string>());
        StringAssert.Contains(absent["message"]?.Value<string>() ?? string.Empty, "was not found");
    }

    [TestMethod]
    public void NonStringScalar_ComesBackInOneInvariantChunk()
    {
        var tree = new TreeDefaultViewModel();
        var node = new TimerNodeViewModel { IntervalMilliseconds = 2500 };
        tree.GetHelper().CreateNode(node);
        var scope = new WorkflowAgentScope(tree);

        // maxChars 1 would split a string; an int is not chunked at all.
        var reply = Read(scope, IdOf(node), "IntervalMilliseconds", maxChars: 1);

        Assert.AreEqual("ok", reply["status"]?.Value<string>());
        Assert.AreEqual("2500", reply["chunk"]?.Value<string>());
        Assert.AreEqual(4, reply["totalLength"]?.Value<int>());
        Assert.AreEqual(JTokenType.Null, reply["nextOffset"]!.Type);

        var boolean = new EnumSelectorNodeViewModel { AutoBroadcast = false };
        var boolTree = new TreeDefaultViewModel();
        boolTree.GetHelper().CreateNode(boolean);
        var boolScope = new WorkflowAgentScope(boolTree);

        var flag = Read(boolScope, IdOf(boolean), "AutoBroadcast", maxChars: 1);
        Assert.AreEqual("false", flag["chunk"]?.Value<string>());
        Assert.AreEqual(JTokenType.Null, flag["nextOffset"]!.Type);
    }

    [TestMethod]
    public void ExpectedHash_GoesStaleAfterAnEdit()
    {
        var scope = PythonScope(new string('a', 1000), out var node);
        var id = IdOf(node);

        var first = Read(scope, id, "Script", maxChars: 100);
        var hash = first["hash"]!.Value<string>();
        Assert.IsNotNull(hash);
        Assert.AreEqual(1000, first["totalLength"]?.Value<int>());

        node.Script = new string('b', 1000);

        var stale = Read(scope, id, "Script", offset: 100, maxChars: 100, expectedHash: hash);
        Assert.AreEqual("stale", stale["status"]?.Value<string>());
        Assert.IsNull(stale["chunk"], "a stale reply must not hand back a chunk from the new version");
        Assert.AreEqual(1000, stale["totalLength"]?.Value<int>());
        Assert.AreNotEqual(hash, stale["hash"]?.Value<string>());
        Assert.AreEqual(JTokenType.Null, stale["nextOffset"]!.Type);
        StringAssert.Contains(stale["message"]?.Value<string>() ?? string.Empty, "restart");

        var current = Read(scope, id, "Script", offset: 0, maxChars: 100, expectedHash: stale["hash"]!.Value<string>());
        Assert.AreEqual("ok", current["status"]?.Value<string>(), "the new hash is the right guard for the rest of the read");
        Assert.AreEqual(new string('b', 100), current["chunk"]?.Value<string>());
    }

    [TestMethod]
    public void Hash_MatchesTheStateDescriptorForTheSameValue()
    {
        var script = new string('q', 1200);
        var scope = PythonScope(script, out var node);
        var id = IdOf(node);

        var state = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var props = (JObject)((JArray)state["nodes"]!)[0][9]!;
        var descriptor = (JObject)props["Script"]!;

        var reply = Read(scope, id, "Script", maxChars: 50);

        Assert.AreEqual(descriptor["length"]?.Value<int>(), reply["totalLength"]?.Value<int>());
        Assert.AreEqual(descriptor["hash"]?.Value<string>(), reply["hash"]?.Value<string>(),
            "the paged read and the snapshot must use the same fingerprint");
        Assert.AreEqual("ReadComponentProperty", descriptor["readWith"]?.Value<string>(),
            "a capped snapshot descriptor must name the tool that can fetch the text");
    }

    [TestMethod]
    public void GetNodeDetail_CapsLargeValuesAndKeepsSmallOnes()
    {
        var script = new string('k', 1000);
        var scope = PythonScope(script, out var node);

        var capped = JObject.Parse(Invoke(scope, "GetNodeDetail", ("nodeIndex", 0)));
        Assert.AreEqual("Parse", capped["Title"]?.Value<string>(), "a small value stays inline");
        var descriptor = (JObject)capped["Script"]!;
        Assert.AreEqual(1000, descriptor["length"]?.Value<int>());
        Assert.AreEqual("ReadComponentProperty", descriptor["readWith"]?.Value<string>());
        StringAssert.Matches(descriptor["hash"]?.Value<string>() ?? string.Empty, new Regex("^[0-9a-f]{16}$"));

        var byId = JObject.Parse(Invoke(scope, "GetNodeDetailById", ("runtimeId", IdOf(node))));
        Assert.AreEqual(1000, ((JObject)byId["Script"]!)["length"]?.Value<int>(),
            "the by-id variant applies the same cap");

        var raised = JObject.Parse(Invoke(scope, "GetNodeDetail", ("nodeIndex", 0), ("maxValueChars", 2000)));
        Assert.AreEqual(script, raised["Script"]?.Value<string>(), "a raised cap inlines the value");

        var uncapped = JObject.Parse(Invoke(scope, "GetNodeDetailById", ("runtimeId", IdOf(node)), ("maxValueChars", 0)));
        Assert.AreEqual(script, uncapped["Script"]?.Value<string>(), "0 means no cap");
    }

    [TestMethod]
    public void ReadComponentProperty_IsChargedToTheReadBudget()
    {
        var scope = PythonScope("abc", out var node);
        scope.ConfigureMaxReadToolCalls(1);

        var first = Read(scope, IdOf(node), "Script");
        Assert.AreEqual("ok", first["status"]?.Value<string>(), "the first read is inside the budget");

        var refused = JObject.Parse(Invoke(scope, "ListNodes"));
        Assert.AreEqual("error", refused["status"]?.Value<string>());
        StringAssert.Contains(refused["message"]?.Value<string>() ?? string.Empty, "Query tool call limit",
            "a second read must be refused by the read cap — that only happens if ReadComponentProperty spent a read call");
    }

    [TestMethod]
    public void LegacyReads_AreUnaffectedByTheDetailCap()
    {
        var script = new string('m', 1000);
        var scope = PythonScope(script, out _);

        var list = JArray.Parse(Invoke(scope, "ListNodes"));
        Assert.AreEqual(script, list[0]!["Script"]?.Value<string>(), "ListNodes keeps its original uncapped shape");

        var state = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var smallProps = (JObject)((JArray)state["nodes"]!)[0][9]!;
        Assert.AreEqual(JTokenType.Object, smallProps["Script"]!.Type,
            "GetWorkflowState keeps its own default cap");
    }
}

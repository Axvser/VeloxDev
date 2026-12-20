using Microsoft.Extensions.AI;
using System;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;

namespace VeloxDev.Extensions.Test.Agent.Tools;

[TestClass]
public class AgentToolRegistryTests
{
    private static AgentToolRegistration Registration(
        string name, AgentToolSourceKind kind, string? id = null)
        => new(
            new AgentToolDescriptor
            {
                Name = name,
                Source = new AgentToolSource(kind, id),
                PermissionCategory = AgentActionCategory.Read,
                BudgetBucket = AgentToolBudgetBucket.Read,
            },
            AIFunctionFactory.Create((Func<string>)(() => "ok"), name));

    [TestMethod]
    public void DuplicateNames_ThrowWithBothSources()
    {
        var error = Assert.ThrowsExactly<AgentToolRegistrationException>(() => new AgentToolRegistry(
        [
            new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = "mcp__filesystem__read",
                    RawName = "read",
                    Source = new AgentToolSource(AgentToolSourceKind.McpServer, "filesystem"),
                    PermissionCategory = AgentActionCategory.Execute,
                    BudgetBucket = AgentToolBudgetBucket.Write,
                },
                AIFunctionFactory.Create((Func<string>)(() => "ok"), "mcp__filesystem__read")),
            new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = "mcp__filesystem__read",
                    RawName = "read",
                    Source = new AgentToolSource(AgentToolSourceKind.McpServer, "other"),
                    PermissionCategory = AgentActionCategory.Execute,
                    BudgetBucket = AgentToolBudgetBucket.Write,
                },
                AIFunctionFactory.Create((Func<string>)(() => "ok"), "mcp__filesystem__read")),
        ]));

        Assert.AreEqual("mcp__filesystem__read", error.ToolName);
        Assert.HasCount(2, error.Conflicting);
    }

    [TestMethod]
    public void InvalidCanonicalNames_AreRejected()
    {
        var error = Assert.ThrowsExactly<AgentToolRegistrationException>(() => new AgentToolRegistry(
        [
            Registration("has space", AgentToolSourceKind.Workflow),
        ]));

        Assert.AreEqual("has space", error.ToolName);
    }

    [TestMethod]
    public void NonMcpTool_CannotUseTheReservedMcpPrefix()
    {
        var error = Assert.ThrowsExactly<AgentToolRegistrationException>(() => new AgentToolRegistry(
        [
            Registration("mcp__forged", AgentToolSourceKind.Custom),
        ]));

        Assert.AreEqual("mcp__forged", error.ToolName);
    }

    [TestMethod]
    public void McpNames_AreInjectiveAcrossServerAndToolBoundaries()
    {
        var left = AgentToolNameEncoding.ForMcp("a_b", "c");
        var right = AgentToolNameEncoding.ForMcp("a", "b_c");

        Assert.AreNotEqual(left, right);
        Assert.IsTrue(AgentToolNameEncoding.IsValidCanonicalName(left));
        Assert.IsTrue(AgentToolNameEncoding.IsValidCanonicalName(right));
    }

    [TestMethod]
    public void McpNames_AreBoundedAndValidForLongInputs()
    {
        var name = AgentToolNameEncoding.ForMcp(new string('s', 80), new string('t', 80));

        Assert.IsLessThanOrEqualTo(AgentToolNameEncoding.MaxNameLength, name.Length);
        Assert.IsTrue(AgentToolNameEncoding.IsValidCanonicalName(name));
    }
}

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Threading;
using System.Linq;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Skills;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Extensions.Test.Agent.Workflow;

/// <summary>
/// Coverage for <see cref="WorkflowAgentContextProvider"/>: that it re-renders when the scope changes,
/// reuses the previous render when nothing did, never returns null, and keeps its session-state key
/// unique per scope.
/// </summary>
[TestClass]
public class WorkflowAgentContextProviderTests
{
    private static WorkflowAgentScope ScopeWithSkills()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetSkills(new SkillScope());
        scope.Skills!.SetSource(new TestSkillSource());
        scope.Skills.Refresh();
        return scope;
    }

    [TestMethod]
    public void BuildContext_ContributesOnlyTheSelectionInstructions()
    {
        var scope = ScopeWithSkills();
        scope.ConfigurePermissions(VeloxDev.AI.Safety.AgentPermissions.None);
        var context = new WorkflowAgentContextProvider(scope).BuildContext();

        Assert.IsNull(context.Instructions, "a scope with no selected nodes and no permissions contributes no instructions");
        Assert.IsNotEmpty(context.Tools!);
    }

    [TestMethod]
    public void ToolsAddedBetweenRuns_AppearInTheNextRender()
    {
        var mcp = new McpScope();
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetMcps(mcp);
        var provider = new WorkflowAgentContextProvider(scope);
        var canonical = AgentToolNameEncoding.ForMcp("late", "late_tool");

        var first = provider.BuildContext();
        CollectionAssert.DoesNotContain(first.Tools!.Select(t => t.Name).ToArray(), canonical);

        mcp.SeedLoadedTools("late", [AIFunctionFactory.Create(() => "ok", "late_tool")]);
        var second = provider.BuildContext();

        CollectionAssert.Contains(second.Tools!.Select(t => t.Name).ToArray(), canonical,
            "an MCP server added between agent runs must reach the next run's tool list");
    }

    [TestMethod]
    public void BuildContext_NeverReturnsNull()
    {
        // A scope with no skills and no MCP servers still has to produce an AIContext: the framework
        // dereferences the result, and a null there fails the whole invocation rather than contributing
        // nothing.
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());
        var context = new WorkflowAgentContextProvider(scope).BuildContext();

        Assert.IsNotNull(context);
        Assert.IsNotNull(context.Tools);
    }

    [TestMethod]
    public void BuildContext_AlwaysCarriesTheToolSet()
    {
        var scope = ScopeWithSkills();
        var provider = new WorkflowAgentContextProvider(scope);

        var first = provider.BuildContext();
        var second = provider.BuildContext();

        Assert.IsNotEmpty(first.Tools!, "the built-in workflow tools must be offered");
        CollectionAssert.Contains(first.Tools!.Select(t => t.Name).ToArray(), "ListNodes");
        Assert.AreEqual(first.Instructions, second.Instructions, "an unchanged scope must render the same text");
    }

    [TestMethod]
    public void BuildContext_ReusesTheRenderWhileNothingChanges()
    {
        var scope = ScopeWithSkills();
        var provider = new WorkflowAgentContextProvider(scope);

        var first = provider.BuildContext();
        var second = provider.BuildContext();

        Assert.AreSame(first.Tools, second.Tools, "an unchanged scope must not re-wrap the tool set");
        Assert.AreSame(first, second,
            "and must not re-wrap the context either — an idle turn is meant to allocate nothing at all");
    }

    [TestMethod]
    public void BuildContext_DoesNotReRenderOnASkillToggle()
    {
        // The inverse of the skill provider's own rebuild test, and the point of splitting the caches: a
        // skill switch must not churn the workflow slice, which cannot have changed.
        var scope = ScopeWithSkills();
        var provider = new WorkflowAgentContextProvider(scope);

        var before = provider.BuildContext();
        scope.Skills!.Disable("smart-layout");
        var after = provider.BuildContext();

        Assert.AreSame(before.Tools, after.Tools, "a skill toggle must not rebuild the workflow slice");
    }

    [TestMethod]
    public void ProviderInstructions_OmitTheStaticCorpus()
    {
        var scope = ScopeWithSkills();
        var staticPrompt = scope.ProvideProgressiveContextPrompt();

        // When skills are under dynamic management the provider owns them; leaving them in the static
        // prompt as well would send the whole corpus twice.
        Assert.IsFalse(staticPrompt.Contains("Skill: SlotEnumerator"),
            "the static prompt must not carry the skill corpus once the provider renders it");
    }

    [TestMethod]
    public void StateKeys_AreUniquePerScope()
    {
        // The framework throws when two providers attached to one agent share a state key, and the base
        // default is the concrete type name — so two trees would collide without an override.
        var first = new WorkflowAgentContextProvider(new WorkflowAgentScope(new TreeDefaultViewModel()));
        var second = new WorkflowAgentContextProvider(new WorkflowAgentScope(new TreeDefaultViewModel()));

        Assert.HasCount(1, first.StateKeys);
        Assert.AreNotEqual(first.StateKeys[0], second.StateKeys[0]);
    }

    [TestMethod]
    public void CreateContextProviders_ComposesWorkflowThenSkillThenMcp()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .SetMcps(new McpScope())          // deliberately attached before skills
            .SetSkills(new SkillScope());

        var providers = scope.CreateContextProviders();

        // Fixed order, not attachment order: the framework concatenates what providers contribute, so the
        // sequence the host happened to call the Set* methods in must not decide how the prompt reads.
        Assert.HasCount(3, providers);
        Assert.IsInstanceOfType<WorkflowAgentContextProvider>(providers[0]);
        Assert.IsInstanceOfType<SkillAgentContextProvider>(providers[1]);
        Assert.IsInstanceOfType<McpAgentContextProvider>(providers[2]);
    }

    [TestMethod]
    public void CreateContextProviders_AppendsHostFactoriesAfterTheSubsystems()
    {
        var scope = ScopeWithSkills().SetContextProvider(s => new ExtraProvider());

        var providers = scope.CreateContextProviders();

        Assert.HasCount(3, providers, "the scope, its skill subsystem, and the host's own");
        Assert.IsInstanceOfType<ExtraProvider>(providers[^1], "a host's provider goes last");
    }

    /// <summary>A stand-in for a host-authored provider — deliberately <i>not</i> a second
    /// <see cref="WorkflowAgentContextProvider"/>, since two of those over one scope share a state key
    /// and the framework rejects that at agent construction.</summary>
    private sealed class ExtraProvider : AIContextProvider
    {
    }

    [TestMethod]
    public void CreateToolkit_ReturnsOneInstancePerScope()
    {
        // The toolkit owns the call counters and the snapshot history, so a second instance would give
        // its holder a separate budget and a separate diff baseline.
        var scope = ScopeWithSkills();

        Assert.AreSame(scope.CreateToolkit(), scope.CreateToolkit());
        Assert.AreSame(scope.CreateToolkit(), scope.CreateToolkit());
    }

    [TestMethod]
    public void CreateToolkit_FromProviderAndCaller_IsTheSameInstance()
    {
        var scope = ScopeWithSkills();

        var fromCaller = scope.CreateToolkit();
        scope.BuildDynamicTools();

        Assert.AreSame(fromCaller, scope.CreateToolkit());
    }

    // ── Attachment wiring ────────────────────────────────────────────────────

    /// <summary>Records marshalled work so the tests can prove a list really is bound to the host thread.</summary>
    private sealed class CountingContext : SynchronizationContext
    {
        public int Marshalled { get; private set; }

        public override void Send(SendOrPostCallback d, object? state)
        {
            Marshalled++;
            base.Send(d, state);
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            Marshalled++;
            base.Post(d, state);
        }
    }

    [TestMethod]
    public void SetSynchronizationContext_ReachesAnAlreadyAttachedSkillScope()
    {
        // Status.Skills is an ObservableCollection meant to be bound; if the context never reaches the
        // skill scope, a refresh mutates it from whatever thread happened to call.
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetSkills(new SkillScope());
        var context = new CountingContext();

        scope.SetSynchronizationContext(context);
        scope.Skills!.SetSource(new TestSkillSource());
        scope.Skills.Refresh();

        Assert.IsTrue(context.Marshalled > 0, "a refresh must run through the scope's UI context");
    }

    [TestMethod]
    public void SetSkills_AfterTheContext_IsBoundToo()
    {
        // The fluent chain is the host's to order; attaching in either order must end up bound.
        var context = new CountingContext();
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetSynchronizationContext(context);

        scope.SetSkills(new SkillScope());
        scope.Skills!.SetSource(new TestSkillSource());
        scope.Skills.Refresh();

        Assert.IsTrue(context.Marshalled > 0, "attaching after the context must still bind the skill list");
    }

    [TestMethod]
    public void CreateSkillToolkit_FollowsThePromptLanguage()
    {
        // The tools read skill text while the prompt advertises it; if the two disagree, load_skill
        // answers in a language the conversation is not being held in.
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .ConfigurePromptLanguage(AgentLanguages.Chinese)
            .SetSkills(new SkillScope());

        Assert.AreEqual(AgentLanguages.Chinese, scope.CreateSkillToolkit().Language);
    }

    [TestMethod]
    public void CreateSkillToolkit_WithoutSkills_SaysWhatIsMissing()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => scope.CreateSkillToolkit());
        Assert.Contains("SetSkills", ex.Message);
    }

    [TestMethod]
    public void SetSkills_MissingRoot_ExposesNoBuiltInCorpus()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .SetSkills(Path.Combine(TestPaths.Temp, "veloxdev-nonexistent-" + Guid.NewGuid().ToString("N")));

        Assert.IsEmpty(scope.Skills!.Status.Skills);
        Assert.AreEqual(0, scope.Skills.Status.ActiveCount);
    }
}

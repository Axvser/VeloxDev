using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Test.Agent.SubAgents;
using VeloxDev.Extensions.Test.Agent.Workflow.Functions;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent;

/// <summary>
/// The agent-side seams resolved from a tree's graph scope: tool providers, validators, pipeline stages,
/// interaction handlers, the permission judge, context provider factories, the workflow loader, the media
/// transcoder and the sub-agent factory.
/// </summary>
[TestClass]
public class AgentServiceInjectionTests
{
    private static ServiceProvider Build(Action<WorkflowServiceConfiguration>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private static TreeDefaultViewModel Bind(IServiceProvider provider)
    {
        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        return tree;
    }

    [TestMethod]
    public void GraphToolProvider_JoinsTheToolListAndThePrompt()
    {
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentToolProvider>(
            new DelegateAgentToolProvider(
                () => [AIFunctionFactory.Create((Func<string>)(() => "ok"), "ScopedProbe")],
                "Use ScopedProbe.",
                queryOnly: true)));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        Assert.IsTrue(scope.ProvideTools().Any(tool => tool.Name == "ScopedProbe"));
        StringAssert.Contains(scope.ProvideProgressiveContextPrompt(), "Use ScopedProbe.");
    }

    [TestMethod]
    public void GraphValidator_RunsAfterTheStructuralChecks()
    {
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IWorkflowTreeValidator>(
            new ProbeValidator()));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var records = JToken.Parse(WorkflowToolInvoker.Invoke(scope, "ValidateWorkflow"));
        StringAssert.Contains(records.ToString(), ProbeValidator.Message);
    }

    [TestMethod]
    public async Task GraphPipelineStage_ReceivesPublishedEvents()
    {
        var stage = new ProbeStage();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentPipelineStage>(stage));
        using var tree = Bind(provider);
        await using var scope = tree.AsAgentScope();

        await scope.Pipeline.PublishAsync(new AgentToolCallStarted("probe"));

        Assert.AreEqual(1, stage.Count);
    }

    [TestMethod]
    public void GraphMediaTranscoder_FillsOptionsThatHaveNone()
    {
        var transcoder = new DelegateAgentMediaTranscoder((media, _, _) => Task.FromResult(media));
        using var provider = Build(workflow => workflow.ApplicationServices.AddSingleton<IAgentMediaTranscoder>(transcoder));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        Assert.AreSame(transcoder, scope.CreateMediaOptions().Transcoder);
    }

    [TestMethod]
    public void GraphPermissionJudge_IsUsedInAutoMode()
    {
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentPermissionJudge>(
            new DelegateAgentPermissionJudge(_ => PermissionDecision.Deny)));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var invocation = new ToolInvocation("probe", AgentActionCategory.Edit, null, new Dictionary<string, object?>());

        Assert.AreEqual(PermissionDecision.Deny, scope.PermissionPolicy.Evaluate(invocation));
    }

    [TestMethod]
    public void ExplicitPermissionJudge_WinsOverTheGraphScope()
    {
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentPermissionJudge>(
            new DelegateAgentPermissionJudge(_ => PermissionDecision.Deny)));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope().WithPermissionJudge((Func<ToolInvocation, PermissionDecision>?)null);

        Assert.IsNull(scope.PermissionPolicy.Judge);
    }

    [TestMethod]
    public void GraphConfirmationAndSelectionHandlers_RegisterTheInteractionTools()
    {
        using var provider = Build(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentConfirmationHandler>(
                new DelegateAgentConfirmationHandler(args =>
                {
                    args.Result = AgentConfirmationResult.AllowOnce;
                    return Task.CompletedTask;
                }));
            workflow.GraphServices.AddSingleton<IAgentSelectionHandler>(
                new DelegateAgentSelectionHandler(args =>
                {
                    args.SelectedOption = args.Options[0];
                    return Task.CompletedTask;
                }));
        });
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var confirmed = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "RequestConfirmation", ("operationKey", "probe"), ("description", "Probe the handler.")));
        var selected = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "RequestSelection", ("prompt", "Pick one."), ("optionsJson", "[\"A\",\"B\"]"), ("freeTextPrompt", "Other")));

        Assert.AreEqual("ok", confirmed["status"]?.Value<string>(), confirmed.ToString());
        Assert.AreEqual("A", selected["chosen"]?.Value<string>(), selected.ToString());
    }

    [TestMethod]
    public void GraphContextProviderFactory_IsInvokedByCreateContextProviders()
    {
        var calls = 0;
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentContextProviderFactory>(
            new DelegateAgentContextProviderFactory(scope =>
            {
                calls++;
                return new WorkflowAgentContextProvider(scope);
            })));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        scope.CreateContextProviders();

        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void GraphWorkflowLoader_IsUsedByLoadWorkflow()
    {
        var loader = new ProbeLoader();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IWorkflowLoader>(loader));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();
        var before = scope.Tree;

        var restored = scope.LoadWorkflow("{}");

        Assert.AreEqual(1, loader.Count);
        Assert.AreNotSame(before, restored);
        Assert.AreSame(restored, scope.Tree);
        (restored as IDisposable)?.Dispose();
    }

    [TestMethod]
    public void GraphSubAgentFactory_IsUsedByTheParameterlessWithSubAgents()
    {
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<ISubAgentAgentFactory>(
            new DelegateSubAgentAgentFactory((scope, _) =>
                new InstantChatClient().AsAIAgent(scope.CreateContextProviders()))));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        scope.WithSubAgents();

        Assert.IsNotNull(scope.SubAgents);
    }

    [TestMethod]
    public void GraphSkillSource_IsAttachedByWithSkills()
    {
        var source = new ProbeSkillSource();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<ISkillSource>(source));
        using var tree = Bind(provider);

        var scope = tree.AsAgentScope().WithSkills();
        Assert.IsNotNull(scope.Skills);
        scope.Skills!.Refresh();

        Assert.IsTrue(scope.Skills.Status.Skills.Any(skill => skill.Name == "probe"));
    }

    private sealed class ProbeSkillSource : ISkillSource
    {
        public SkillSourceKind Kind => SkillSourceKind.Embedded;

        public IReadOnlyList<SkillDescriptor> Discover()
            => [new SkillDescriptor { Name = "probe", Description = "probe skill", Source = SkillSourceKind.Embedded }];

        public string? ReadBody(string skillName, AgentLanguages language) => "probe body";

        public string? ReadResource(string skillName, string relativePath, AgentLanguages language) => null;
    }

    private sealed class ProbeValidator : IWorkflowTreeValidator
    {
        internal const string Message = "scoped validator ran";

        public string Name => "scoped-probe";

        public IEnumerable<WorkflowValidationIssue> Validate(ITreeComponent tree)
            => [new WorkflowValidationIssue("info", -1, null, Message, "PROBE")];
    }

    private sealed class ProbeStage : IAgentPipelineStage
    {
        public int Count;

        public ValueTask OnEventAsync(
            AgentEvent agentEvent, Func<AgentEvent, ValueTask> next, CancellationToken cancellationToken)
        {
            Count++;
            return next(agentEvent);
        }
    }

    private sealed class ProbeLoader : IWorkflowLoader
    {
        public int Count;

        public ITreeComponent Load(string document)
        {
            Count++;
            return new TreeDefaultViewModel();
        }
    }
}

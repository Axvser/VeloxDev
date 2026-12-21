using Demo.DependencyInjection;
using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.AI;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.Cli.Protocol;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace Demo;

/// <summary>Full-demo helper selection; all component helpers come from the graph locator.</summary>
public sealed class DemoHelperLocator : IHelperLocator
{
    public ITreeHelper? LocateTree(ITreeComponent tree)
        => tree is TreeViewModel ? new AgentHelper() : null;

    public INodeHelper? LocateNode(INodeComponent node) => node switch
    {
        ControllerViewModel => new NodeHelper(),
        TimerNodeViewModel => new TimerHelper(),
        PythonScriptNodeViewModel => new PythonHelper(),
        EnumSelectorNodeViewModel => new EnumSelectorHelper(),
        _ => null,
    };

    public ISlotHelper? LocateSlot(ISlotComponent slot)
        => slot is SlotViewModel ? new SlotHelper() : null;

    public ILinkHelper? LocateLink(ILinkComponent link)
        => link is LinkViewModel ? new LinkHelper() : null;
}

/// <summary>The demo locator as a CLI plugin, so a headless CLI composes it with other node libraries.</summary>
public sealed class DemoCliPlugin : ICliPlugin
{
    /// <inheritdoc />
    public string Name => "DemoWorkflow";

    /// <inheritdoc />
    public void Configure(ICliServiceRegistry services)
        => services.Add(CliServiceScope.Application, typeof(IHelperLocator), new DemoHelperLocator());

    /// <inheritdoc />
    public void Initialize(ICliHostContext host)
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

/// <summary>One process-wide container for the full workflow demos.</summary>
public static class DemoWorkflowServices
{
    private static readonly object Gate = new();
    private static ServiceProvider? provider;

    /// <summary>Binds the demo container to <paramref name="tree"/>, building it on first use.</summary>
    public static void Bind(ITreeComponent tree)
    {
        ServiceProvider services;
        lock (Gate)
        {
            if (provider is null)
            {
                var collection = new ServiceCollection();
                collection.AddVeloxDev(workflow =>
                {
                    // Component helpers stay on the locator: they are per-component and created by the tree.
                    workflow.ApplicationServices.AddSingleton<IHelperLocator>(new DemoHelperLocator());

                    // Host capabilities that are not per-view state. The tree graph is the scope: validator,
                    // skills, tools, loader, sub-agent factory and judge are reached through it directly.
                    workflow.GraphServices.AddSingleton<IWorkflowTreeValidator>(new DemoTreeValidator());
                    workflow.GraphServices.AddSingleton<ISkillSource>(new DemoSkillSource());
                    workflow.GraphServices.AddSingleton<IAgentToolProvider>(new DemoToolProvider());
                    workflow.GraphServices.AddSingleton<IWorkflowLoader>(new DemoWorkflowLoader());
                    workflow.GraphServices.AddSingleton<ISubAgentAgentFactory>(new DemoSubAgentAgentFactory());
                    var agentConfig = new AgentConfigViewModel
                    {
                        Permissions = AgentPermissionGroups.Default,
                        PromptLanguage = AgentLanguages.English,
                        OutputLanguage = AgentLanguages.Chinese,
                        MaxToolCalls = 200,
                        AllowNodeExecution = true,
                    };
                    agentConfig.SetAllowedGenericCommands(["ReceiveCommand"]);
                    workflow.GraphServices.AddSingleton(agentConfig);
                    workflow.GraphServices.AddSingleton<IAgentConfigStore>(new FileAgentConfigStore());

                    // Session forwarding: metadata, every turn/tool/LLM message, and sub-agent lifecycle.
                    // The demo taps them into Debug output; a host projects them into its own panel/store.
                    workflow.GraphServices.AddSingleton<IAgentSessionAccessor>(new DemoSessionAccessor());
                    workflow.GraphServices.AddSingleton<IAgentSessionObserver>(new DemoSessionObserver());
                    workflow.GraphServices.AddSingleton<IAgentToolInterceptor>(new DemoToolInterceptor());
                    workflow.GraphServices.AddSingleton<IAgentChatInterceptor>(new DemoChatInterceptor());
                    workflow.GraphServices.AddSingleton<ISubAgentObserver>(new DemoSubAgentObserver());

                    // The demo has no media input path yet; registering the seam is what lets a platform host
                    // assign DemoMediaTranscoder.Handler without rebuilding the scope.
                    workflow.ApplicationServices.AddSingleton<IAgentMediaTranscoder>(new DemoMediaTranscoder());

                    // One observer per Agent-started run, composed with the demo's own run rows.
                    workflow.RuntimeServices.AddScoped<IExecutionObserver, DemoExecutionObserver>();
                });
                provider = collection.BuildServiceProvider();
            }

            services = provider;
        }

        tree.Services(services);
    }
}

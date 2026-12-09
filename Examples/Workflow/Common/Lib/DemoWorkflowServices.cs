using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Cli.Protocol;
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
                    workflow.ApplicationServices.AddSingleton<IHelperLocator>(new DemoHelperLocator()));
                provider = collection.BuildServiceProvider();
            }

            services = provider;
        }

        tree.Services(services);
    }
}

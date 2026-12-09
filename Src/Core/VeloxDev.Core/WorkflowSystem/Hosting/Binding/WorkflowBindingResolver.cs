using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>Resolves a component's binding from its graph scope, then the application root.</summary>
public static class WorkflowBindingResolver
{
    /// <summary>Locates a custom binding or returns <c>null</c> when the default should be used.</summary>
    public static IGraphBindingControl? Resolve(IWorkflowComponent component)
    {
        if (HostOf(component)?.Services is { } graph &&
            TryGet(graph, out IBindingLocator graphLocator))
            return graphLocator.Locate(component);

        if (WorkflowServices.Root is { } root &&
            TryGet(root, out IBindingLocator applicationLocator))
            return applicationLocator.Locate(component);

        return null;
    }

    private static bool TryGet<T>(IWorkflowServiceProvider provider, out T service)
        where T : class
    {
        try
        {
            return provider.TryGet(out service);
        }
        catch (InvalidOperationException)
        {
            service = null!;
            return false;
        }
    }

    private static IGraphServiceHost? HostOf(IWorkflowComponent component) => component switch
    {
        IGraphServiceHost host => host,
        ITreeComponent tree => tree.GetHelper() as IGraphServiceHost,
        INodeComponent node => node.Parent as IGraphServiceHost
            ?? node.Parent?.GetHelper() as IGraphServiceHost,
        ISlotComponent slot => slot.Parent?.Parent as IGraphServiceHost
            ?? slot.Parent?.Parent?.GetHelper() as IGraphServiceHost,
        ILinkComponent link => (link.Sender?.Parent?.Parent ?? link.Receiver?.Parent?.Parent) as IGraphServiceHost
            ?? (link.Sender?.Parent?.Parent ?? link.Receiver?.Parent?.Parent)?.GetHelper() as IGraphServiceHost,
        _ => null,
    };
}

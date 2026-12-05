using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The default tree helper when no explicit <c>[WorkflowBuilder.Tree&lt;THelper&gt;]</c> is supplied. It resolves
/// an optional locator/behavior from the tree's graph scope and otherwise behaves like <see cref="TreeHelper"/>.
/// </summary>
public class ContainerTreeHelper : ContainerTreeHelper<ITreeComponent>
{
    /// <summary>Creates a helper with virtualization off.</summary>
    public ContainerTreeHelper() : base()
    {
    }

    /// <summary>Creates a helper with virtualization on.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public ContainerTreeHelper(double cellSize) : base(cellSize)
    {
    }
}

/// <summary>Generic form of <see cref="ContainerTreeHelper"/>.</summary>
public class ContainerTreeHelper<T> : TreeHelper<T>, IWorkflowContainerHelper
    where T : class, ITreeComponent
{
    private IWorkflowBindingHost? bindingHost;
    private ITreeComponent? installedTree;
    private ITreeBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    /// <summary>Creates a helper with virtualization off.</summary>
    public ContainerTreeHelper() : base()
    {
    }

    /// <summary>Creates a helper with virtualization on.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public ContainerTreeHelper(double cellSize) : base(cellSize)
    {
    }

    /// <inheritdoc />
    public override void Install(ITreeComponent tree)
    {
        base.Install(tree);
        installedTree = tree;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = tree as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            if (true)
                ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }
    }

    /// <inheritdoc />
    public override void Uninstall(ITreeComponent tree)
    {
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        appliedGeneration = int.MinValue;
        installed = false;
        DetachBehavior(tree);
        installedTree = null;
        base.Uninstall(tree);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedTree is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        DetachBehavior(installedTree);
        behavior = Resolve<ITreeBehavior>(host);
        if (behavior is not null)
        {
            try
            {
                behavior.Attach(this, installedTree);
            }
            catch
            {
                behavior = null;
            }
        }
    }

    private void DetachBehavior(ITreeComponent tree)
    {
        if (behavior is null) return;
        try
        {
            behavior.Detach(this, tree);
        }
        catch
        {
            // A behavior failure must not strand the binding transition.
        }
        behavior = null;
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        return TryLocateFrom(host?.Services, installedTree) ||
               TryLocateFrom(WorkflowServices.Root, installedTree);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, ITreeComponent? tree)
    {
        if (provider is null || tree is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator? locator)) return false;
        var located = locator!.LocateTree(tree);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        tree.SetHelper(located);
        return true;
    }

    private static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host);
}

/// <summary>
/// The default node helper when no explicit <c>[WorkflowBuilder.Node&lt;THelper&gt;]</c> is supplied. It resolves
/// an optional locator/behavior from the graph scope and otherwise behaves like <see cref="NodeHelper"/>.
/// </summary>
public class ContainerNodeHelper : ContainerNodeHelper<INodeComponent>
{
}

/// <summary>Generic form of <see cref="ContainerNodeHelper"/>.</summary>
public class ContainerNodeHelper<T> : NodeHelper<T>, IWorkflowContainerHelper
    where T : class, INodeComponent
{
    private IWorkflowBindingHost? bindingHost;
    private INodeComponent? installedNode;
    private INodeReceiveBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    /// <inheritdoc />
    public override void Install(INodeComponent node)
    {
        base.Install(node);
        installedNode = node;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = node as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }
    }

    /// <inheritdoc />
    public override void Uninstall(INodeComponent node)
    {
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        installedNode = null;
        behavior = null;
        appliedGeneration = int.MinValue;
        installed = false;
        base.Uninstall(node);
    }

    /// <inheritdoc />
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => behavior is null ? base.ReceiveAsync(context, ct) : behavior.ReceiveAsync(this, context, ct);

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedNode is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        behavior = Resolve<INodeReceiveBehavior>(host);
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        return TryLocateFrom(host?.Services, installedNode) ||
               TryLocateFrom(WorkflowServices.Root, installedNode);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, INodeComponent? node)
    {
        if (provider is null || node is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator? locator)) return false;
        var located = locator!.LocateNode(node);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        node.SetHelper(located);
        return true;
    }

    private static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host);
}

/// <summary>
/// The default slot helper when no explicit <c>[WorkflowBuilder.Slot&lt;THelper&gt;]</c> is supplied.
/// </summary>
public class ContainerSlotHelper : ContainerSlotHelper<ISlotComponent>
{
}

/// <summary>Generic form of <see cref="ContainerSlotHelper"/>.</summary>
public class ContainerSlotHelper<T> : SlotHelper<T>, IWorkflowContainerHelper
    where T : class, ISlotComponent
{
    private IWorkflowBindingHost? bindingHost;
    private ISlotComponent? installedSlot;
    private ISlotBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    /// <inheritdoc />
    public override void Install(ISlotComponent slot)
    {
        base.Install(slot);
        installedSlot = slot;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = slot as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }
    }

    /// <inheritdoc />
    public override void Uninstall(ISlotComponent slot)
    {
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        installedSlot = null;
        appliedGeneration = int.MinValue;
        installed = false;
        DetachBehavior(slot);
        base.Uninstall(slot);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedSlot is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        DetachBehavior(installedSlot);
        behavior = Resolve<ISlotBehavior>(host);
        if (behavior is not null)
        {
            try
            {
                behavior.Attach(this, installedSlot);
            }
            catch
            {
                behavior = null;
            }
        }
    }

    private void DetachBehavior(ISlotComponent slot)
    {
        if (behavior is null) return;
        try
        {
            behavior.Detach(this, slot);
        }
        catch
        {
        }
        behavior = null;
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        return TryLocateFrom(host?.Services, installedSlot) ||
               TryLocateFrom(WorkflowServices.Root, installedSlot);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, ISlotComponent? slot)
    {
        if (provider is null || slot is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator? locator)) return false;
        var located = locator!.LocateSlot(slot);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        slot.SetHelper(located);
        return true;
    }

    private static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host);
}

/// <summary>
/// The default link helper when no explicit <c>[WorkflowBuilder.Link&lt;THelper&gt;]</c> is supplied.
/// </summary>
public class ContainerLinkHelper : ContainerLinkHelper<ILinkComponent>
{
}

/// <summary>Generic form of <see cref="ContainerLinkHelper"/>.</summary>
public class ContainerLinkHelper<T> : LinkHelper<T>, IWorkflowContainerHelper
    where T : class, ILinkComponent
{
    private IWorkflowBindingHost? bindingHost;
    private ILinkComponent? installedLink;
    private ILinkBehavior? behavior;
    private int appliedGeneration = int.MinValue;
    private bool installed;
    private IDisposable? rootSubscription;
    private IGraphBinding? observedBinding;

    /// <inheritdoc />
    public override void Install(ILinkComponent link)
    {
        base.Install(link);
        installedLink = link;
        installed = true;
        rootSubscription = WorkflowServices.SubscribeRootChanged(OnRootChanged);
        bindingHost = link as IWorkflowBindingHost;
        if (bindingHost is not null)
        {
            appliedGeneration = int.MinValue;
            bindingHost.BindingResolved += OnBindingResolved;
            ApplyBinding(bindingHost.Binding);
        }
        else
        {
            ApplyBinding(null);
        }
    }

    /// <inheritdoc />
    public override void Uninstall(ILinkComponent link)
    {
        if (bindingHost is not null) bindingHost.BindingResolved -= OnBindingResolved;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = null;
        rootSubscription?.Dispose();
        rootSubscription = null;
        bindingHost = null;
        installedLink = null;
        appliedGeneration = int.MinValue;
        installed = false;
        DetachBehavior(link);
        base.Uninstall(link);
    }

    private void OnRootChanged()
    {
        appliedGeneration = int.MinValue;
        ApplyBinding(bindingHost?.Binding);
    }

    private void OnBindingChanged(object? sender, GraphBindingChangedEventArgs e)
    {
        if (bindingHost is not null) ApplyBinding(observedBinding);
    }

    private void OnBindingResolved(object? sender, GraphBindingResolvedEventArgs e)
    {
        if (bindingHost is null) return;
        if (observedBinding is not null) observedBinding.Changed -= OnBindingChanged;
        observedBinding = e.Binding;
        observedBinding.Changed += OnBindingChanged;
        ApplyBinding(observedBinding);
    }

    private void ApplyBinding(IGraphBinding? state)
    {
        if (!installed || installedLink is null) return;
        if (state is not null && !state.IsCurrent(state.Generation)) return;

        var generation = state?.Generation ?? int.MinValue;
        if (generation == appliedGeneration) return;
        appliedGeneration = generation;

        var host = state?.Host;
        if (TryLocate(host)) return;

        DetachBehavior(installedLink);
        behavior = Resolve<ILinkBehavior>(host);
        if (behavior is not null)
        {
            try
            {
                behavior.Attach(this, installedLink);
            }
            catch
            {
                behavior = null;
            }
        }
    }

    private void DetachBehavior(ILinkComponent link)
    {
        if (behavior is null) return;
        try
        {
            behavior.Detach(this, link);
        }
        catch
        {
        }
        behavior = null;
    }

    private bool TryLocate(IGraphServiceHost? host)
    {
        return TryLocateFrom(host?.Services, installedLink) ||
               TryLocateFrom(WorkflowServices.Root, installedLink);
    }

    private bool TryLocateFrom(IWorkflowServiceProvider? provider, ILinkComponent? link)
    {
        if (provider is null || link is null || !WorkflowBindingLookup.TryGet(provider, out IHelperLocator? locator)) return false;
        var located = locator!.LocateLink(link);
        if (located is null || ReferenceEquals(located, this) || located is IWorkflowContainerHelper) return false;
        link.SetHelper(located);
        return true;
    }

    private static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
        => WorkflowBindingLookup.Resolve<TService>(host);
}

internal static class WorkflowBindingLookup
{
    public static bool TryGet<TService>(IWorkflowServiceProvider provider, out TService? value) where TService : class
    {
        try
        {
            return provider.TryGet(out value);
        }
        catch (InvalidOperationException)
        {
            value = null;
            return false;
        }
    }

    public static TService? Resolve<TService>(IGraphServiceHost? host) where TService : class
    {
        if (host?.Services is { } services && TryGet(services, out TService? found)) return found;
        return WorkflowServices.Root is { } root && TryGet(root, out TService? fallback) ? fallback : null;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class HelperLocatorTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable)
            disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void GraphLocator_SelectsTreeAndNodeHelpers()
    {
        var treeHelper = new ProbeTreeHelper();
        var nodeHelper = new ProbeNodeHelper();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(
                new FixedLocator(tree: treeHelper, node: nodeHelper)));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        Assert.AreSame(treeHelper, tree.GetHelper());

        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        _ = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None).GetAwaiter().GetResult();
        Assert.AreSame(nodeHelper, node.GetHelper());
    }

    [TestMethod]
    public void NodeLocator_IsResolvedOnAttach()
    {
        var nodeHelper = new ProbeNodeHelper();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(
                new FixedLocator(node: nodeHelper)));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        Assert.AreSame(nodeHelper, node.GetHelper());
    }

    [TestMethod]
    public void NullLocator_FallsBackToTheBehaviourContract()
    {
        var behavior = new MarkerBehavior("behaviour");
        using var provider = Build(configuration =>
        {
            configuration.GraphServices.AddSingleton<IHelperLocator>(new FixedLocator());
            configuration.GraphServices.AddSingleton<INodeReceiveBehavior>(behavior);
        });
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None).GetAwaiter().GetResult();
        Assert.AreEqual("behaviour", result);
        Assert.IsInstanceOfType<ContainerNodeHelper>(node.GetHelper());
        Assert.AreEqual(1, behavior.Calls);
    }

    [TestMethod]
    public void ContainerLocatorResult_IsIgnoredInsteadOfRecursing()
    {
        var behavior = new MarkerBehavior("fallback");
        using var provider = Build(configuration =>
        {
            configuration.GraphServices.AddSingleton<IHelperLocator>(
                new FixedLocator(node: new ContainerNodeHelper()));
            configuration.GraphServices.AddSingleton<INodeReceiveBehavior>(behavior);
        });
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var result = node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None).GetAwaiter().GetResult();
        Assert.AreEqual("fallback", result);
        Assert.AreEqual(1, behavior.Calls);
    }

    [TestMethod]
    public void ApplicationLocator_SelectsSlotAndLinkHelpers()
    {
        var slotHelper = new ProbeSlotHelper();
        var linkHelper = new ProbeLinkHelper();
        using var provider = Build(configuration =>
            configuration.ApplicationServices.AddSingleton<IHelperLocator>(
                new FixedLocator(slot: slotHelper, link: linkHelper)));
        provider.UseVeloxDev();

        var slot = new SlotDefaultViewModel();
        Assert.AreSame(slotHelper, slot.GetHelper());

        var link = new LinkDefaultViewModel();
        Assert.AreSame(linkHelper, link.GetHelper());
    }

    [TestMethod]
    public void ExplicitHelper_IsNotAffectedByTheLocator()
    {
        var locator = new FixedLocator(node: new ProbeNodeHelper());
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(locator));
        provider.UseVeloxDev();

        var node = new ExplicitTestNode();
        Assert.IsInstanceOfType<ExplicitHelper>(node.GetHelper());
        Assert.IsNotInstanceOfType<ContainerNodeHelper>(node.GetHelper());
    }

    [TestMethod]
    public void GraphLocatorScopes_AreIsolatedPerTree()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddScoped<IHelperLocator>(_ =>
                new FixedLocator(tree: new ProbeTreeHelper())));
        provider.UseVeloxDev();

        using var first = new TreeDefaultViewModel();
        using var second = new TreeDefaultViewModel();

        Assert.AreNotSame(first.GetHelper(), second.GetHelper());
    }

    [TestMethod]
    public void DisposingATreeWithALocatedHelper_DoesNotThrow()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(
                new FixedLocator(tree: new ProbeTreeHelper())));
        provider.UseVeloxDev();

        var tree = new TreeDefaultViewModel();
        tree.Dispose();
        tree.Dispose();
    }

    [TestMethod]
    public void ProviderAttachedAfterConstruction_RebindsTheHelper()
    {
        WorkflowServices.Detach();
        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var nodeHelper = new ProbeNodeHelper();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(new FixedLocator(node: nodeHelper)));
        provider.UseVeloxDev();

        Assert.AreSame(nodeHelper, node.GetHelper());
    }

    [TestMethod]
    public void LatestGraphHostWinsAndOldGenerationIsStale()
    {
        var state = new GraphBinding();
        var seen = 0;
        state.Changed += (_, e) => seen = e.Generation;
        state.SetGraphHost(null);
        var first = state.Generation;
        state.SetGraphHost(null);
        Assert.AreEqual(2, seen);
        Assert.IsFalse(state.IsCurrent(first));
        Assert.IsTrue(state.IsCurrent(state.Generation));
    }

    private static ServiceProvider Build(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private sealed class FixedLocator(
        ITreeHelper? tree = null,
        INodeHelper? node = null,
        ISlotHelper? slot = null,
        ILinkHelper? link = null) : IHelperLocator
    {
        public ITreeHelper? LocateTree(ITreeComponent component) => tree;
        public INodeHelper? LocateNode(INodeComponent component) => node;
        public ISlotHelper? LocateSlot(ISlotComponent component) => slot;
        public ILinkHelper? LocateLink(ILinkComponent component) => link;
    }

    private sealed class MarkerBehavior(string marker) : INodeReceiveBehavior
    {
        public int Calls { get; private set; }

        public Task<object?> ReceiveAsync(INodeHelper helper, ITaskContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<object?>(marker);
        }
    }

    private sealed class ProbeTreeHelper : TreeHelper<ITreeComponent>;
    private sealed class ProbeNodeHelper : NodeHelper<INodeComponent>;
    private sealed class ProbeSlotHelper : SlotHelper<ISlotComponent>;
    private sealed class ProbeLinkHelper : LinkHelper<ILinkComponent>;
}

[TestClass]
[DoNotParallelize]
public sealed class BindingLifecycleTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable) disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void SlotAndLink_BindWhenTheirGraphParentAppears()
    {
        var slotHelper = new ProbeSlotHelper();
        var linkHelper = new ProbeLinkHelper();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(
                new FixedLocator(slot: slotHelper, link: linkHelper)));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        var slot = new SlotDefaultViewModel();
        node.GetHelper().CreateSlot(slot);
        Assert.AreSame(slotHelper, slot.GetHelper());

        var link = new LinkDefaultViewModel { Sender = slot, Receiver = slot };
        Assert.AreSame(linkHelper, link.GetHelper());
    }

    [TestMethod]
    public void VirtualLink_BindsToTheTreesGraph()
    {
        var linkHelper = new ProbeLinkHelper();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IHelperLocator>(new FixedLocator(link: linkHelper)));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        Assert.AreSame(linkHelper, tree.VirtualLink.GetHelper());
    }

    [TestMethod]
    public void ReparentingAResolvesTheNewGraphBehaviour()
    {
        using var provider = Build(configuration =>
            configuration.GraphServices.AddScoped<INodeReceiveBehavior>(_ => new Marks(Guid.NewGuid().ToString("N"))));
        provider.UseVeloxDev();

        using var firstTree = new TreeDefaultViewModel();
        using var secondTree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        firstTree.GetHelper().CreateNode(node);
        var before = Drive(node);

        secondTree.GetHelper().CreateNode(node);
        var after = Drive(node);

        Assert.IsNotNull(before);
        Assert.IsNotNull(after);
        Assert.AreNotEqual(before, after);
    }

    private static ServiceProvider Build(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private static object? Drive(NodeDefaultViewModel node)
        => node.GetHelper().ReceiveAsync(new TaskContext(), CancellationToken.None).GetAwaiter().GetResult();

    private sealed class Marks(string value) : INodeReceiveBehavior
    {
        public Task<object?> ReceiveAsync(INodeHelper helper, ITaskContext context, CancellationToken cancellationToken)
            => Task.FromResult<object?>(value);
    }

    private sealed class FixedLocator(
        ISlotHelper? slot = null,
        ILinkHelper? link = null) : IHelperLocator
    {
        public ITreeHelper? LocateTree(ITreeComponent component) => null;
        public INodeHelper? LocateNode(INodeComponent component) => null;
        public ISlotHelper? LocateSlot(ISlotComponent component) => slot;
        public ILinkHelper? LocateLink(ILinkComponent component) => link;
    }

    private sealed class ProbeSlotHelper : SlotHelper<ISlotComponent>;
    private sealed class ProbeLinkHelper : LinkHelper<ILinkComponent>;
}

[TestClass]
[DoNotParallelize]
public sealed class BindingLocatorTests
{
    [TestCleanup]
    public void Cleanup()
    {
        if (WorkflowServices.Detach() is IDisposable disposable) disposable.Dispose();
        WorkflowScopeDiagnostics.Reset();
    }

    [TestMethod]
    public void GraphBindingLocator_SuppliesTheComponentBinding()
    {
        var binding = new RecordingBinding();
        using var provider = Build(configuration =>
            configuration.GraphServices.AddSingleton<IBindingLocator>(new FixedBindingLocator(binding)));
        provider.UseVeloxDev();

        using var tree = new TreeDefaultViewModel();
        var node = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(node);

        Assert.AreSame(binding, node.Binding);
        Assert.AreSame(binding, ((IWorkflowBindingHost)node).Binding);
        Assert.AreSame(tree, binding.Host);
        Assert.IsTrue(binding.SetCalls > 0);
    }

    [TestMethod]
    public void ApplicationBindingLocator_IsTheFallback()
    {
        var binding = new RecordingBinding();
        using var provider = Build(configuration =>
            configuration.ApplicationServices.AddSingleton<IBindingLocator>(new FixedBindingLocator(binding)));
        provider.UseVeloxDev();

        var node = new NodeDefaultViewModel();

        Assert.AreSame(binding, node.Binding);
        Assert.AreEqual(0, binding.SetCalls);
    }

    [TestMethod]
    public void NoBindingLocator_UsesTheDefaultGraphBinding()
    {
        using var provider = Build(_ => { });
        provider.UseVeloxDev();

        var node = new NodeDefaultViewModel();

        Assert.IsInstanceOfType<GraphBinding>(node.Binding);
    }

    [TestMethod]
    public void GeneratedComponentBinding_IsReadOnlyAndHooked()
    {
        using var provider = Build(_ => { });
        provider.UseVeloxDev();


        using var tree = new TreeDefaultViewModel();
        var node = new DefaultDiNode();
        tree.GetHelper().CreateNode(node);

        Assert.IsInstanceOfType<IGraphBinding>(node.Binding);
        Assert.AreEqual(1, node.BindingCreated);
        Assert.IsTrue(node.BindingChanged > 0);
    }

    private static ServiceProvider Build(Action<WorkflowServiceConfiguration> configure)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private sealed class FixedBindingLocator(IGraphBindingControl binding) : IBindingLocator
    {
        public IGraphBindingControl? Locate(IWorkflowComponent component) => binding;
    }

    private sealed class RecordingBinding : IGraphBinding, IGraphBindingControl
    {
        private int generation;
        private IGraphServiceHost? host;

        public event EventHandler<GraphBindingChangedEventArgs>? Changed;
        public IGraphServiceHost? Host => host;
        public int Generation => generation;
        public GraphBindingPhase Phase => host is null ? GraphBindingPhase.Unbound : GraphBindingPhase.Bound;
        public int SetCalls { get; private set; }

        public bool IsCurrent(int value) => value == generation;

        public void SetGraphHost(IGraphServiceHost? value)
        {
            SetCalls++;
            host = value;
            generation++;
            Changed?.Invoke(this, new GraphBindingChangedEventArgs(value, generation));
        }

        public void Detach() => SetGraphHost(null);
    }
}

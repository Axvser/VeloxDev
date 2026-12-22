using System;
using System.Collections.ObjectModel;
using System.Threading;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;

/// <summary>The default implementation of <see cref="ITreeComponent"/>.</summary>
public sealed partial class TreeDefaultViewModel : ITreeComponent, IRuntimeIdentifiable, IGraphServiceHost, IWorkflowServiceBinder, IWorkflowBindingHost, IDisposable
#if NET8_0_OR_GREATER
    , IAsyncDisposable
#endif
{
    private ITreeHelper helper = new ContainerTreeHelper();
    private IWorkflowServiceScope? graphScope;
    private readonly object graphScopeGate = new();
    private IWorkflowServiceRoot? servicesRoot;
    private int closeState;

    /// <inheritdoc />
    private IGraphBinding? binding;
    private readonly GraphBinding fallbackBinding = new();

    /// <inheritdoc />
    public event EventHandler<GraphBindingResolvedEventArgs>? BindingResolved;

    /// <summary>The graph-host binding supplied by the graph/application locator.</summary>
    public IGraphBinding Binding
    {
        get
        {
            if (binding is not null) return binding;

            if (WorkflowBindingResolver.Resolve(this) is IGraphBinding located)
            {
                binding = located;
                BindingResolved?.Invoke(this, new GraphBindingResolvedEventArgs(binding));
                return binding;
            }

            BindingResolved?.Invoke(this, new GraphBindingResolvedEventArgs(fallbackBinding));
            return fallbackBinding;
        }
    }

    /// <summary>The helper that carries this component's behaviour.</summary>
    public ITreeHelper Helper
    {
        get => helper;
        private set
        {
            if (ReferenceEquals(helper, value)) return;
            OnPropertyChanging(nameof(Helper));
            helper = value;
            OnPropertyChanged(nameof(Helper));
        }
    }

    /// <inheritdoc />
    public string RuntimeId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>The graph-scoped provider, created lazily from the bound workflow root.</summary>
    IWorkflowServiceProvider? IGraphServiceHost.Services
    {
        get
        {
            if (Volatile.Read(ref closeState) != 0) return null;

            var currentRoot = Volatile.Read(ref servicesRoot);
            if (graphScope is null && currentRoot is not null)
            {
                lock (graphScopeGate)
                {
                    if (graphScope is null && currentRoot is not null)
                        graphScope = WorkflowScopeFactory.Create(WorkflowScopeKind.Graph, currentRoot);
                }
            }

            return graphScope is not null ? graphScope : currentRoot;
        }
    }

    /// <summary>Binds the workflow service root and rebuilds the graph scope from it.</summary>
    void IWorkflowServiceBinder.BindServices(IWorkflowServiceRoot services)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        if (Volatile.Read(ref closeState) != 0)
            throw new ObjectDisposedException(nameof(TreeDefaultViewModel));

        IWorkflowServiceScope? previous;
        lock (graphScopeGate)
        {
            if (ReferenceEquals(servicesRoot, services)) return;
            servicesRoot = services;
            previous = graphScope;
            graphScope = null;
        }

        previous?.Dispose();
        binding = null;
        (Helper as IWorkflowServiceRootSink)?.NotifyServicesChanged();

        // 虚拟链接不属于任何节点，scope 变化不经过 helper 的通知链；重设 host 让它的 binding 重新解析 locator。
        (Binding as IGraphBindingControl)?.SetGraphHost(this);
        if (virtualLink is IWorkflowBindingHost linkHost)
            (linkHost.Binding as IGraphBindingControl)?.SetGraphHost(this);
    }

    /// <summary>Creates the component and installs its default helper.</summary>
    public TreeDefaultViewModel()
    {
        InitializeWorkflow();
        (Binding as IGraphBindingControl)?.SetGraphHost(this);
        if (virtualLink is IWorkflowBindingHost linkBinding)
            (linkBinding.Binding as IGraphBindingControl)?.SetGraphHost(this);
    }

    [VeloxProperty] private CanvasLayout layout = new();
    [VeloxProperty] private ILinkComponent virtualLink = null!;
    [VeloxProperty] private ObservableCollection<INodeComponent> nodes = [];
    [VeloxProperty] private ObservableCollection<ILinkComponent> links = [];
    [VeloxProperty] private Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>> linksMap = [];

    [VeloxCommand]
    private Task CreateNode(object? parameter, CancellationToken ct)
    {
        if (parameter is not INodeComponent node) return Task.CompletedTask;
        Helper.CreateNode(node);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task SetPointer(object? parameter, CancellationToken ct)
    {
        if (parameter is not Anchor anchor) return Task.CompletedTask;
        Helper.SetPointer(anchor);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task ResetVirtualLink(object? parameter, CancellationToken ct)
    {
        Helper.ResetVirtualLink();
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task SendConnection(object? parameter, CancellationToken ct)
    {
        if (parameter is not ISlotComponent slot) return Task.CompletedTask;
        Helper.SendConnection(slot);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task ReceiveConnection(object? parameter, CancellationToken ct)
    {
        if (parameter is not ISlotComponent slot) return Task.CompletedTask;
        Helper.ReceiveConnection(slot);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task Submit(object? parameter, CancellationToken ct)
    {
        if (parameter is not IActionPair actionPair) return Task.CompletedTask;
        Helper.Submit(actionPair);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task Redo(object? parameter, CancellationToken ct)
    {
        Helper.Redo();
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task Undo(object? parameter, CancellationToken ct)
    {
        Helper.Undo();
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private async Task Close(object? parameter, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref closeState, 1) != 0) return;
        try
        {
            await Helper.CloseAsync();
        }
        finally
        {
            graphScope?.Dispose();
            graphScope = null;
            servicesRoot = null;
            (Binding as IGraphBindingControl)?.Detach();
            if (virtualLink is IWorkflowBindingHost linkBinding)
                (linkBinding.Binding as IGraphBindingControl)?.Detach();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Close(null, CancellationToken.None).GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

#if NET8_0_OR_GREATER
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Close(null, CancellationToken.None).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
#endif

    /// <inheritdoc />
    public ITreeHelper GetHelper() => Helper;
    /// <inheritdoc />
    public void InitializeWorkflow()
    {
        Helper.Install(this);
    }
    /// <inheritdoc />
    public void SetHelper(ITreeHelper helper)
    {
        if (ReferenceEquals(Helper, helper)) return;
        Helper.Uninstall(this);
        Helper = helper;
        helper.Install(this);
        if (virtualLink is IWorkflowBindingHost linkBinding)
            (linkBinding.Binding as IGraphBindingControl)?.SetGraphHost(this);
    }
}

using System.Collections.ObjectModel;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;

/// <summary>The default implementation of <see cref="INodeComponent"/>.</summary>
public sealed partial class NodeDefaultViewModel : INodeComponent, IRuntimeIdentifiable, IWorkflowBindingHost
{
    private INodeHelper helper = new ContainerNodeHelper();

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
    public INodeHelper Helper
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

    /// <summary>Creates the component and installs its default helper.</summary>
    public NodeDefaultViewModel() { InitializeWorkflow(); }

    [VeloxProperty] private ITreeComponent? parent = null;
    private Anchor anchor = new();
    private Size size = new();
    [VeloxProperty] private ObservableCollection<ISlotComponent> slots = [];
    private readonly WorkflowNodeScaleTracker _scaleTracker = new();

    // 热路径（空间索引、组边界、移动/缩放碰撞检测、框选）按世界帧读写时绕过 Collapse/Expand 的临时对象；
    // 这些访问器只给同程序集的几何辅助使用。
    internal Anchor StoredAnchor => anchor;
    internal Size StoredSize => size;
    internal double StoredAnchorX => anchor.Horizontal;
    internal double StoredAnchorY => anchor.Vertical;
    internal int StoredAnchorLayer => anchor.Layer;
    internal double StoredSizeWidth => size.Width;
    internal double StoredSizeHeight => size.Height;

    // Anchor/Size are hand-written (not [VeloxProperty]) so their getters can collapse toward the
    // world origin by the layout scale. The stored fields keep the original world values. The canvas
    // geometry is the same in both zoom modes — ViewportCenter zoom keeps the pivot under the viewport
    // center purely by scrolling, so the origin collapse here stays correct for both.
    /// <inheritdoc />
    public Anchor Anchor
    {
        get => anchor.Collapse(Parent?.Layout?.Scale);
        set
        {
            if (global::System.Object.Equals(anchor, value)) return;
            var old = anchor;
            OnPropertyChanging(nameof(Anchor));
            OnAnchorChanging(old, value);
            anchor = value;
            OnAnchorChanged(old, value);
            OnPropertyChanged(nameof(Anchor));
        }
    }
    partial void OnAnchorChanging(Anchor oldValue, Anchor newValue);
    partial void OnAnchorChanged(Anchor oldValue, Anchor newValue);

    /// <inheritdoc />
    public Size Size
    {
        get => size.Collapse(Parent?.Layout?.Scale);
        set
        {
            if (global::System.Object.Equals(size, value)) return;
            var old = size;
            OnPropertyChanging(nameof(Size));
            OnSizeChanging(old, value);
            size = value;
            OnSizeChanged(old, value);
            OnPropertyChanged(nameof(Size));
        }
    }
    partial void OnSizeChanging(Size oldValue, Size newValue);
    partial void OnSizeChanged(Size oldValue, Size newValue);

    partial void OnParentChanged(ITreeComponent? oldValue, ITreeComponent? newValue)
    {
        _scaleTracker.Attach(newValue, OnScaleDirty);
        if (Binding is IGraphBindingControl control)
            control.SetGraphHost(newValue as IGraphServiceHost);
    }

    private void OnScaleDirty()
    {
        OnPropertyChanged(nameof(Anchor));
        OnPropertyChanged(nameof(Size));
    }

    [VeloxCommand]
    private Task Move(object? parameter, CancellationToken ct)
    {
        if (parameter is not Offset offset) return Task.CompletedTask;
        Helper.Move(offset);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task SetAnchor(object? parameter, CancellationToken ct)
    {
        if (parameter is not Anchor anchor) return Task.CompletedTask;
        Helper.SetAnchor(anchor);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task SetSize(object? parameter, CancellationToken ct)
    {
        if (parameter is not Size scale) return Task.CompletedTask;
        Helper.SetSize(scale);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task CreateSlot(object? parameter, CancellationToken ct)
    {
        if (parameter is not ISlotComponent slot) return Task.CompletedTask;
        Helper.CreateSlot(slot);
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private Task Delete(object? parameter, CancellationToken ct)
    {
        Helper.Delete();
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private async Task<object?> Receive(object? parameter, CancellationToken ct)
    {
        var ctx = parameter as ITaskContext ?? new TaskContext(NodeInput.Single(new InputArrival(value: parameter)));
        return await Helper.ReceiveAsync(ctx, ct);
    }
    [VeloxCommand]
    private async Task Broadcast(object? parameter, CancellationToken ct)
    {
        await Helper.BroadcastAsync(parameter, ct);
    }
    [VeloxCommand]
    private async Task ReverseBroadcast(object? parameter, CancellationToken ct)
    {
        await Helper.ReverseBroadcastAsync(parameter, ct);
    }
    [VeloxCommand]
    private async Task Close(object? parameter, CancellationToken ct)
    {
        await Helper.CloseAsync();
    }

    /// <inheritdoc />
    public INodeHelper GetHelper() => Helper;
    /// <inheritdoc />
    public void InitializeWorkflow()
    {
        Helper.Install(this);
    }
    /// <inheritdoc />
    public void SetHelper(INodeHelper helper)
    {
        if (ReferenceEquals(Helper, helper)) return;
        Helper.Uninstall(this);
        Helper = helper;
        helper.Install(this);
    }
}

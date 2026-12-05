using System;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;

/// <summary>The default implementation of <see cref="ILinkComponent"/>.</summary>
public sealed partial class LinkDefaultViewModel : IConnectionPreviewLink, IRuntimeIdentifiable, IWorkflowBindingHost
{
    private ILinkHelper helper = new ContainerLinkHelper();
    private ConnectionPreviewState preview = ConnectionPreviewState.None;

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
    public ILinkHelper Helper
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
    public LinkDefaultViewModel() { InitializeWorkflow(); }

    [VeloxProperty] private ISlotComponent sender = new SlotDefaultViewModel();
    [VeloxProperty] private ISlotComponent receiver = new SlotDefaultViewModel();
    [VeloxProperty] private bool isVisible = false;

    [VeloxCommand]
    private Task Delete(object? parameter, CancellationToken ct)
    {
        Helper.Delete();
        return Task.CompletedTask;
    }
    [VeloxCommand]
    private async Task Close(object? parameter, CancellationToken ct)
    {
        await Helper.CloseAsync();
    }

    /// <inheritdoc />
    public ILinkHelper GetHelper() => Helper;
    /// <inheritdoc />
    public ConnectionPreviewState Preview => preview;
    /// <inheritdoc />
    public void SetPreview(ConnectionPreviewState state)
    {
        if (preview == state) return;
        preview = state;
        OnPropertyChanged(nameof(Preview));
    }
    /// <inheritdoc />
    public void InitializeWorkflow()
    {
        Helper.Install(this);
    }
    /// <inheritdoc />
    public void SetHelper(ILinkHelper helper)
    {
        if (ReferenceEquals(Helper, helper)) return;
        Helper.Uninstall(this);
        Helper = helper;
        helper.Install(this);
    }

    partial void OnSenderChanged(ISlotComponent oldValue, ISlotComponent newValue)
    {
        DetachEndpoint(oldValue);
        AttachEndpoint(newValue);
        UpdateBinding();
    }

    partial void OnReceiverChanged(ISlotComponent oldValue, ISlotComponent newValue)
    {
        DetachEndpoint(oldValue);
        AttachEndpoint(newValue);
        UpdateBinding();
    }

    private void AttachEndpoint(ISlotComponent? slot)
    {
        if (slot is IWorkflowBindingHost host) host.Binding.Changed += OnEndpointBindingChanged;
    }

    private void DetachEndpoint(ISlotComponent? slot)
    {
        if (slot is IWorkflowBindingHost host) host.Binding.Changed -= OnEndpointBindingChanged;
    }

    private void OnEndpointBindingChanged(object? sender, GraphBindingChangedEventArgs e) => UpdateBinding();

    private void UpdateBinding()
    {
        var host = sender?.Parent?.Parent as IGraphServiceHost
                   ?? receiver?.Parent?.Parent as IGraphServiceHost;
        if (host is not null || Binding.Host is null)
            (Binding as IGraphBindingControl)?.SetGraphHost(host);
    }
}

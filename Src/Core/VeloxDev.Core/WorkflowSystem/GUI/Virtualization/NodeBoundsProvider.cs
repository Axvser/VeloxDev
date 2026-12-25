using System.ComponentModel;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A wrapper that provides spatial bounds for a workflow node.
/// This enables nodes to participate in the generic <see cref="SpatialGridHashMap{T}"/> spatial indexing.
/// </summary>
internal sealed class NodeBoundsProvider : ISpatialBoundsProvider, IDisposable
{
    private static readonly PropertyChangedEventArgs BoundsChangedEventArgs = new(nameof(Bounds));

    private readonly INodeComponent _node;
    private Viewport _cachedBounds;
    private bool _disposed;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal NodeBoundsProvider(INodeComponent node)
    {
        _node = node ?? throw new ArgumentNullException(nameof(node));
        _cachedBounds = GetCurrentBounds();
        Subscribe();
    }

    /// <summary>
    /// Gets the associated node view model.
    /// </summary>
    internal INodeComponent Node => _node;

    /// <inheritdoc/>
    public Viewport Bounds => _cachedBounds;

    private void Subscribe()
    {
        if (_node is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged += OnNodePropertyChanged;
        }
    }

    private void Unsubscribe()
    {
        if (_node is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged -= OnNodePropertyChanged;
        }
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(INodeComponent.Anchor) ||
            e.PropertyName == nameof(INodeComponent.Size))
        {
            UpdateBounds();
        }
    }

    private void UpdateBounds()
    {
        var newBounds = GetCurrentBounds();
        if (!_cachedBounds.Equals(newBounds))
        {
            _cachedBounds = newBounds;
            PropertyChanged?.Invoke(this, BoundsChangedEventArgs);
        }
    }

    private Viewport GetCurrentBounds()
    {
        WorkflowNodeEx.ReadViewGeometry(_node, out var h, out var v, out var width, out var height);
        // A NaN or infinite anchor means the node has no usable position.
        // Return empty bounds so the spatial grid places this in the pending
        // queue rather than indexing at NaN coordinates.
        if (double.IsNaN(h) || double.IsNaN(v) ||
            double.IsInfinity(h) || double.IsInfinity(v))
        {
            return Viewport.Empty;
        }
        return new Viewport(h, v, width, height);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unsubscribe();
    }
}

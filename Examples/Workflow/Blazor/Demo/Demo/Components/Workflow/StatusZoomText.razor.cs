using System.ComponentModel;
using Microsoft.AspNetCore.Components;
using VeloxDev.WorkflowSystem;

namespace Demo.Components.Workflow;

/// <summary>
/// The status bar's zoom percentage. Subscribes to the layout itself so a zoom step re-renders only this
/// text instead of the whole page.
/// </summary>
public partial class StatusZoomText : ComponentBase, IDisposable
{
    private CanvasLayout? _layout;

    /// <summary>Gets or sets the layout whose scale is shown.</summary>
    [Parameter]
    public CanvasLayout? Layout { get; set; }

    private string ZoomText
    {
        get
        {
            var scale = Layout?.Scale.Horizontal ?? 1d;
            return scale > 0
                ? $"{Math.Round(100d / scale):0}%"
                : "—";
        }
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        if (ReferenceEquals(_layout, Layout))
        {
            return;
        }

        Detach();
        _layout = Layout;
        if (_layout is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged += OnLayoutChanged;
        }
    }

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CanvasLayout.Scale))
        {
            _ = InvokeAsync(StateHasChanged);
        }
    }

    private void Detach()
    {
        if (_layout is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged -= OnLayoutChanged;
        }

        _layout = null;
    }

    /// <inheritdoc />
    public void Dispose() => Detach();
}

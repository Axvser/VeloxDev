using System.ComponentModel;
using Demo.ViewModels;
using Microsoft.AspNetCore.Components;

namespace Demo.Components.Workflow;

/// <summary>
/// The status bar's visible-element count. Re-renders only this text when virtualization reshapes the
/// visible set, so scrolling does not re-render the whole page.
/// </summary>
public partial class StatusVisibleText : ComponentBase, IDisposable
{
    private TreeViewModel? _tree;

    /// <summary>Gets or sets the tree whose visible count is shown.</summary>
    [Parameter]
    public TreeViewModel? Tree { get; set; }

    private string VisibleText => Tree?.VisibleElementText ?? "0";

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        if (ReferenceEquals(_tree, Tree))
        {
            return;
        }

        Detach();
        _tree = Tree;
        if (_tree is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged += OnTreeChanged;
        }
    }

    private void OnTreeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TreeViewModel.VisibleElementText)
            or nameof(TreeViewModel.VisibleNodeCount)
            or nameof(TreeViewModel.VisibleLinkCount)
            or nameof(TreeViewModel.VisibleElementCount))
        {
            _ = InvokeAsync(StateHasChanged);
        }
    }

    private void Detach()
    {
        if (_tree is INotifyPropertyChanged notifier)
        {
            notifier.PropertyChanged -= OnTreeChanged;
        }

        _tree = null;
    }

    /// <inheritdoc />
    public void Dispose() => Detach();
}

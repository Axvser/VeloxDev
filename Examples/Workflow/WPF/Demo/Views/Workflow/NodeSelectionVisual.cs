using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Demo.ViewModels;
using VeloxDev.WorkflowSystem;

namespace Demo.Views.Workflow;

/// <summary>
/// Paints the host-side multi-selection on a node card.
/// </summary>
/// <remarks>
/// Separate from <see cref="AgentSelectionVisual"/>: this helper follows the tree's
/// <see cref="NodeSelectionViewModel"/> membership and writes an attached flag that <c>CardTheme.xaml</c>
/// turns into an accent border. Nothing is added to the node view model.
/// </remarks>
public static class NodeSelectionVisual
{
    /// <summary>Whether this view's node is in the host-side multi-selection.</summary>
    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.RegisterAttached(
            "IsSelected", typeof(bool), typeof(NodeSelectionVisual), new PropertyMetadata(false));

    /// <summary>Gets the attached selection flag.</summary>
    public static bool GetIsSelected(DependencyObject element) => (bool)element.GetValue(IsSelectedProperty);

    /// <summary>Sets the attached selection flag.</summary>
    public static void SetIsSelected(DependencyObject element, bool value) => element.SetValue(IsSelectedProperty, value);

    private static readonly ConditionalWeakTable<UserControl, Attachment> Attachments = new();

    /// <summary>Wires one node view to its tree's node selection. Call from the view's constructor.</summary>
    public static void Attach(UserControl view)
    {
        var attachment = Attachments.GetValue(view, static v => new Attachment(v));
        view.DataContextChanged += attachment.OnDataContextChanged;
        view.Loaded += attachment.OnLoaded;
        view.Unloaded += attachment.OnUnloaded;
        attachment.Bind();
    }

    private sealed class Attachment(UserControl view)
    {
        private INodeComponent? _node;
        private NodeSelectionViewModel? _selection;
        private INotifyPropertyChanged? _nodeNotifier;
        private INotifyPropertyChanged? _selectionNotifier;

        internal void Bind()
        {
            var node = view.DataContext as INodeComponent;
            var selection = (node?.Parent as TreeViewModel)?.NodeSelection;
            if (!ReferenceEquals(_node, node) || !ReferenceEquals(_selection, selection))
            {
                DetachNode();
                _node = node;
                _selection = selection;
                _nodeNotifier = node as INotifyPropertyChanged;
                _selectionNotifier = selection as INotifyPropertyChanged;
                if (_nodeNotifier is not null) _nodeNotifier.PropertyChanged += OnNodePropertyChanged;
                if (_selection is not null) _selection.SelectionChanged += OnSelectionChanged;
                if (_selectionNotifier is not null) _selectionNotifier.PropertyChanged += OnSelectionPropertyChanged;
            }

            Apply();
        }

        internal void Detach()
        {
            DetachNode();
            Apply();
        }

        private void Apply()
        {
            var selected = _selection?.IsSelected(_node) == true;
            SetIsSelected(view, selected);
            view.IsHitTestVisible = true;
            var layer = _node?.Anchor.Layer ?? 0;
            Panel.SetZIndex(view, selected && _selection?.IsFrameVisible == true ? 5100 + layer : layer);
        }

        internal void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => Bind();

        internal void OnLoaded(object sender, RoutedEventArgs e) => Bind();

        internal void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

        private void DetachNode()
        {
            if (_nodeNotifier is not null) _nodeNotifier.PropertyChanged -= OnNodePropertyChanged;
            if (_selection is not null) _selection.SelectionChanged -= OnSelectionChanged;
            if (_selectionNotifier is not null) _selectionNotifier.PropertyChanged -= OnSelectionPropertyChanged;
            _nodeNotifier = null;
            _selectionNotifier = null;
            _selection = null;
            _node = null;
        }

        private void OnSelectionChanged() => Apply();

        private void OnSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(NodeSelectionViewModel.IsFrameVisible)) Apply();
        }

        private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(INodeComponent.Anchor)) Apply();
        }
    }
}

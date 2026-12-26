using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Demo.ViewModels;
using VeloxDev.WorkflowSystem;

namespace Demo;

/// <summary>
/// Paints the host-side multi-selection on a node card by toggling the <c>node-selected</c> class. The card style
/// in <c>CardTheme.axaml</c> owns the actual colours, independent from the Agent working set.
/// </summary>
public static class NodeSelectionVisual
{
    private static readonly ConditionalWeakTable<Control, Attachment> Attachments = new();

    /// <summary>Wires one node view to its tree's node selection. Call from the view's constructor.</summary>
    public static void Attach(Control view)
    {
        var attachment = Attachments.GetValue(view, static v => new Attachment(v));
        view.DataContextChanged += (_, _) => attachment.Bind();
        view.AttachedToVisualTree += (_, _) => attachment.Bind();
        view.DetachedFromVisualTree += (_, _) => attachment.Detach();
        attachment.Bind();
    }

    private sealed class Attachment(Control view)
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

        private void Apply()
        {
            var selected = _selection?.IsSelected(_node) == true;
            SetClass(selected);
            view.IsHitTestVisible = true;
            var layer = _node?.Anchor.Layer ?? 0;
            view.ZIndex = selected && _selection?.IsFrameVisible == true ? 5100 + layer : layer;
        }

        private void SetClass(bool selected)
        {
            if (selected) view.Classes.Add("node-selected");
            else view.Classes.Remove("node-selected");
        }
    }
}

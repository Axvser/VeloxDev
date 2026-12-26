using System.ComponentModel;
using System.Runtime.CompilerServices;
using Demo.ViewModels;
using Demo.Workflow;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VeloxDev.WorkflowSystem;

namespace Demo.Views;

/// <summary>
/// Paints the host-side multi-selection on a node card and keeps the Agent working set's violet outline working
/// alongside it. WinUI has no style triggers, so the card's own Border is recoloured in place; node selection wins
/// over Agent selection when both apply.
/// </summary>
public static class NodeSelectionVisual
{
    private static readonly ConditionalWeakTable<UserControl, Attachment> Attachments = new();

    /// <summary>Wires one node view to its tree's node selection and the Agent selection. Call from the view's constructor.</summary>
    public static void Attach(UserControl view)
    {
        var attachment = Attachments.GetValue(view, static v => new Attachment(v));
        view.DataContextChanged += (_, _) => attachment.Bind();
        view.Loaded += (_, _) => attachment.Bind();
        view.Unloaded += (_, _) => attachment.Detach();
        attachment.Bind();
    }

    private sealed class Attachment(UserControl view)
    {
        private INodeComponent? _node;
        private NodeSelectionViewModel? _selection;
        private INotifyPropertyChanged? _nodeNotifier;
        private INotifyPropertyChanged? _selectionNotifier;
        private Border? _card;
        private Brush? _originalBrush;
        private Thickness _originalThickness;
        private bool _captured;

        internal void Bind()
        {
            if (view.DataContext is not INodeComponent node)
            {
                Detach();
                Apply();
                return;
            }

            var selection = (node.Parent as TreeViewModel)?.NodeSelection;
            if (!ReferenceEquals(_node, node) || !ReferenceEquals(_selection, selection))
            {
                Apply();
                DetachNode();
                _node = node;
                _selection = selection;
                _nodeNotifier = node as INotifyPropertyChanged;
                _selectionNotifier = selection as INotifyPropertyChanged;
                if (_nodeNotifier is not null) _nodeNotifier.PropertyChanged += OnNodePropertyChanged;
                if (_selection is not null) _selection.SelectionChanged += OnNodeSelectionChanged;
                if (_selectionNotifier is not null) _selectionNotifier.PropertyChanged += OnSelectionPropertyChanged;
                AgentSelection.Changed += OnAgentSelectionChanged;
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
            if (_selection is not null) _selection.SelectionChanged -= OnNodeSelectionChanged;
            if (_selectionNotifier is not null) _selectionNotifier.PropertyChanged -= OnSelectionPropertyChanged;
            if (_node is not null) AgentSelection.Changed -= OnAgentSelectionChanged;
            _nodeNotifier = null;
            _selectionNotifier = null;
            _selection = null;
            _node = null;
        }

        private void OnNodeSelectionChanged() => Apply();

        private void OnSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(NodeSelectionViewModel.IsFrameVisible)) Apply();
        }

        private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(INodeComponent.Anchor)) Apply();
        }

        private void OnAgentSelectionChanged(INodeComponent node)
        {
            if (ReferenceEquals(node, _node)) Apply();
        }

        private void Apply()
        {
            var nodeSelected = _selection?.IsSelected(_node) == true;
            view.IsHitTestVisible = true;
            var layer = _node?.Anchor.Layer ?? 0;
            Canvas.SetZIndex(view, nodeSelected && _selection?.IsFrameVisible == true ? 5100 + layer : layer);

            var card = _card ??= FindCard(view);
            if (card is null) return;

            var agentSelected = _node is not null && AgentSelection.IsSelected(_node);
            if (!nodeSelected && !agentSelected)
            {
                if (_captured)
                {
                    // The card's normal border may be "no local brush, no thickness" — the style, not this
                    // Border, draws it. Clear the local value rather than writing null back, so the style
                    // takes over again.
                    if (_originalBrush is null) card.ClearValue(Border.BorderBrushProperty);
                    else card.BorderBrush = _originalBrush;

                    card.BorderThickness = _originalThickness;
                    _captured = false;
                }
                return;
            }

            if (!_captured)
            {
                _originalBrush = card.BorderBrush;
                _originalThickness = card.BorderThickness;
                _captured = true;
            }

            card.BorderBrush = nodeSelected
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4F, 0xC1, 0xFF))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xA7, 0x8B, 0xFA));
            card.BorderThickness = new Thickness(2);
        }

        private static Border? FindCard(DependencyObject root)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Border border) return border;
                if (FindCard(child) is { } nested) return nested;
            }

            return null;
        }
    }
}

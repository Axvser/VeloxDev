using System.ComponentModel;
using System.Runtime.CompilerServices;
using Demo.ViewModels;
using Demo.Workflow;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using VeloxDev.WorkflowSystem;

namespace Demo.Controls;

/// <summary>
/// Paints the host-side multi-selection on a node card and keeps the Agent working set's violet outline working
/// alongside it. Node selection wins over Agent selection when both apply.
/// </summary>
public static class NodeSelectionVisual
{
    private static readonly ConditionalWeakTable<ContentView, Attachment> Attachments = new();

    /// <summary>Wires one node view to its tree's node selection and the Agent selection. Call from the view's constructor.</summary>
    public static void Attach(ContentView view)
    {
        var attachment = Attachments.GetValue(view, static v => new Attachment(v));
        view.BindingContextChanged += (_, _) => attachment.Bind();
        view.Loaded += (_, _) => attachment.Bind();
        view.Unloaded += (_, _) => attachment.Detach();
        attachment.Bind();
    }

    private sealed class Attachment(ContentView view)
    {
        private INodeComponent? _node;
        private NodeSelectionViewModel? _selection;
        private INotifyPropertyChanged? _nodeNotifier;
        private INotifyPropertyChanged? _selectionNotifier;
        private Border? _card;
        private Brush? _originalStroke;
        private double _originalThickness;
        private Shadow? _originalShadow;
        private bool _captured;

        internal void Bind()
        {
            if (view.BindingContext is not INodeComponent node)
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
            view.InputTransparent = false;
            view.CascadeInputTransparent = true;
            var layer = _node?.Anchor.Layer ?? 0;
            view.ZIndex = nodeSelected && _selection?.IsFrameVisible == true ? 5100 + layer : layer;

            var card = _card ??= FindCard(view);
            if (card is null) return;

            var agentSelected = _node is not null && AgentSelection.IsSelected(_node);
            if (!nodeSelected && !agentSelected)
            {
                if (_captured)
                {
                    if (_originalStroke is null) card.ClearValue(Border.StrokeProperty);
                    else card.Stroke = _originalStroke;

                    card.StrokeThickness = _originalThickness;
                    card.Shadow = _originalShadow!;
                    _captured = false;
                }
                return;
            }

            if (!_captured)
            {
                _originalStroke = card.Stroke;
                _originalThickness = card.StrokeThickness;
                _originalShadow = card.Shadow;
                _captured = true;
            }

            var brush = new SolidColorBrush(Color.FromArgb(nodeSelected ? "#4FC1FF" : "#A78BFA"));
            card.Stroke = brush;
            card.StrokeThickness = 2;
            card.Shadow = new Shadow { Brush = brush, Radius = 18, Opacity = 0.85f, Offset = Point.Zero };
        }

        private static Border? FindCard(Element element)
        {
            if (element is Border border)
                return border;

            foreach (var child in ((IVisualTreeElement)element).GetVisualChildren())
                if (child is Element nested && FindCard(nested) is { } found)
                    return found;

            return null;
        }
    }
}

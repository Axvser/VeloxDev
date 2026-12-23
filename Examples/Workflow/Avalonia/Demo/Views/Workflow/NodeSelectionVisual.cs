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

        internal void Bind()
        {
            var node = view.DataContext as INodeComponent;
            var selection = (node?.Parent as TreeViewModel)?.NodeSelection;
            if (!ReferenceEquals(_node, node) || !ReferenceEquals(_selection, selection))
            {
                DetachNode();
                _node = node;
                _selection = selection;
                if (_selection is not null) _selection.SelectionChanged += OnSelectionChanged;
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
            if (_selection is not null) _selection.SelectionChanged -= OnSelectionChanged;
            _selection = null;
            _node = null;
        }

        private void OnSelectionChanged() => Apply();

        private void Apply()
        {
            var selected = _selection?.IsSelected(_node) == true;
            SetClass(selected);
            view.IsHitTestVisible = !(_selection?.IsFrameVisible == true && !selected);
        }

        private void SetClass(bool selected)
        {
            if (selected) view.Classes.Add("node-selected");
            else view.Classes.Remove("node-selected");
        }
    }
}

using System.Runtime.CompilerServices;
using Demo.ViewModels;
using Demo.Workflow;
using VeloxDev.WorkflowSystem;

namespace Demo.Controls;

/// <summary>
/// Demo-only: attaches the node context flyout to a card. The card shows the group menu while its node belongs to
/// the host multi-selection, and the shared layout menu otherwise.
/// </summary>
/// <remarks>
/// MAUI shows a view's context flyout on the platform's own right-click / long-press gesture, so the card only
/// declares the flyout; there is no per-platform popup code and no pointer coordinate to convert. The flyout is
/// swapped through <see cref="FlyoutBase.SetContextFlyout"/> when the node selection changes.
/// </remarks>
internal static class LayoutMenu
{
    private static readonly ConditionalWeakTable<View, Attachment> Attachments = new();

    /// <summary>Where the demo's status line listens; <see cref="WorkflowView"/> sets it on construction.</summary>
    public static Action<string>? StatusSink { get; set; }

    /// <summary>Builds the layout and group flyouts and installs the right one as <paramref name="view"/>'s context flyout.</summary>
    public static void Attach(View view)
    {
        var attachment = Attachments.GetValue(view, static v => new Attachment(v));
        view.BindingContextChanged += (_, _) => attachment.Bind();
        view.Loaded += (_, _) => attachment.Bind();
        view.Unloaded += (_, _) => attachment.Detach();
        attachment.Bind();
    }

    private sealed class Attachment(View view)
    {
        private readonly MenuFlyout _layoutMenu = BuildLayoutMenu(view);
        private readonly MenuFlyout _groupMenu = BuildGroupMenu(view);
        private INodeComponent? _node;
        private NodeSelectionViewModel? _selection;

        internal void Bind()
        {
            var node = view.BindingContext as INodeComponent;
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
            FlyoutBase.SetContextFlyout(view, _layoutMenu);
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
            FlyoutBase.SetContextFlyout(view, selected ? _groupMenu : _layoutMenu);
        }
    }

    private static MenuFlyout BuildLayoutMenu(View view)
    {
        var tolerance = 8d;
        var menu = new MenuFlyout();

        var layout = new MenuFlyoutSubItem { Text = "自动布局" };
        foreach (var (label, traversal) in WorkflowLayoutDemo.Traversals)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Clicked += (_, _) => Apply(view, traversal, tolerance);
            layout.Add(item);
        }
        menu.Add(layout);

        var toleranceMenu = new MenuFlyoutSubItem { Text = "布局容差" };
        foreach (var (label, value) in WorkflowLayoutDemo.Tolerances)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Clicked += (_, _) => tolerance = value;
            toleranceMenu.Add(item);
        }
        menu.Add(new MenuFlyoutSeparator());
        menu.Add(toleranceMenu);
        return menu;
    }

    private static MenuFlyout BuildGroupMenu(View view)
    {
        var menu = new MenuFlyout();

        var delete = new MenuFlyoutItem { Text = "删除组内所有成员" };
        delete.Clicked += (_, _) =>
        {
            if (SelectionOf(view) is not { } selection) return;
            var count = selection.DeleteSelected();
            StatusSink?.Invoke($"已删除 {count} 个选中节点");
        };
        menu.Add(delete);

        var fork = new MenuFlyoutItem { Text = "Fork 组内成员（含一样的连接关系）" };
        fork.Clicked += (_, _) =>
        {
            if (SelectionOf(view) is not { } selection) return;
            var (nodes, links) = selection.ForkSelected();
            StatusSink?.Invoke($"已 Fork {nodes} 个节点 · {links} 条连接");
        };
        menu.Add(fork);

        return menu;
    }

    private static NodeSelectionViewModel? SelectionOf(View view)
        => (view.BindingContext as INodeComponent)?.Parent is TreeViewModel tree ? tree.NodeSelection : null;

    private static void Apply(View view, WorkflowLayoutTraversal traversal, double tolerance)
    {
        if (view.BindingContext is not INodeComponent node) return;

        try
        {
            var result = WorkflowLayoutDemo.Arrange(node, traversal, tolerance);
            StatusSink?.Invoke(WorkflowLayoutDemo.Describe(result, $"从 {node.GetType().Name}"));
        }
        catch (Exception ex)
        {
            StatusSink?.Invoke($"布局失败：{ex.Message}");
        }
    }
}

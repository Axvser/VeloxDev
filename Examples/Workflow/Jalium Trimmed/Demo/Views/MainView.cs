using Demo.ViewModels.Workflow;
using Demo.ViewModels.Workflow.Enums;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using Size = VeloxDev.WorkflowSystem.Size;
using TreeView = Demo.Views.Workflow.TreeView;

namespace Demo.Views;

/// <summary>
/// The demo's composition: the workflow tree view, and the sample model behind it.
/// </summary>
/// <remarks>
/// Nothing here wires the surface up — the tree view builds and registers its own parts and
/// <c>WorkflowSurfaceBehavior</c> drives them, so this file only creates the view, builds the sample data and
/// hands the tree over as the data context (the same shape the WPF demo uses).
/// </remarks>
public class MainView : UserControl
{
    public MainView()
    {
        Content = new TreeView
        {
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E)),
        };

        var tree = new TreeViewModel();
        LoadTree(tree);
        DataContext = tree;
        VetoFrameworkGestures(tree);
    }

    /// <summary>
    /// The presses this host has claimed: Shift-drag on the empty canvas, and Ctrl-drag anywhere — the
    /// framework's own hand stands down and the host's takes over.
    /// </summary>
    /// <remarks>
    /// Subscribe, test the condition, set <c>PreventDefault</c> — the whole starting point of a press-and-drag
    /// interaction of one's own. One subscription covers the blank canvas and the cards alike, because the refusal
    /// is read wherever the framework's hand would have started: pan, node drag and slot connection. The wheel is
    /// not on that list — a plain wheel reaches this same subscription as a report and no adapter reads its
    /// verdict, while Ctrl+wheel zoom is the only wheel gesture the framework itself runs. Subscribed to the tree
    /// this view builds and hands over; this demo never swaps it, so one subscription lasts the window's life.
    /// </remarks>
    private static void VetoFrameworkGestures(TreeViewModel tree)
    {
        ((IInputEvents)tree.GetHelper()).Input.PointerPressed += (_, e) =>
        {
            if (e.Modifiers.HasFlag(InputModifiers.Control)
                || (e.Target is null && e.Modifiers.HasFlag(InputModifiers.Shift)))
            {
                e.Handle.PreventDefault = true;
            }
        };
    }

    private static void LoadTree(TreeViewModel tree)
    {
        var size = new Size(260, 180);
        var nodes = new[]
        {
            new NodeViewModel { Name = "Boolean routes", Size = size, Anchor = new Anchor { Horizontal = 80, Vertical = 80 } },
            new NodeViewModel { Name = "Voltage routes", Size = size, Anchor = new Anchor { Horizontal = 400, Vertical = 220 } },
            new NodeViewModel { Name = "Model routes", Size = size, Anchor = new Anchor { Horizontal = 720, Vertical = 80 } },
        };
        foreach (var node in nodes)
        {
            tree.CreateNodeCommand.Execute(node);
        }

        nodes[0].OutputSlots.SetSelector(typeof(bool));
        nodes[1].OutputSlots.SetSelector(typeof(VoltageRange));
        nodes[2].OutputSlots.SetSelector(typeof(ModelProtocol));
        nodes[0].InputSlot.SetChannelCommand.Execute(SlotChannel.OneSource);
        nodes[1].InputSlot.SetChannelCommand.Execute(SlotChannel.MultipleSources);
        nodes[2].InputSlot.SetChannelCommand.Execute(SlotChannel.OneSource);
    }
}

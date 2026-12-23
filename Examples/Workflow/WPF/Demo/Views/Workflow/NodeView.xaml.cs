using System.Windows.Controls;

namespace Demo.Views.Workflow;

public partial class NodeView : UserControl
{
    public NodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}
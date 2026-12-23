using Avalonia.Controls;

namespace Demo;

public partial class NodeView : UserControl
{
    public NodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}
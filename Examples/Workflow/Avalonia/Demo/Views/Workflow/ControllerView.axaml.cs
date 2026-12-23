using Avalonia.Controls;

namespace Demo;

public partial class ControllerView : UserControl
{
    public ControllerView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}
using Avalonia.Controls;

namespace Demo;

public partial class TimerNodeView : UserControl
{
    public TimerNodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}

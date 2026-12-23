using System.Windows.Controls;

namespace Demo.Views.Workflow;

public partial class TimerNodeView : UserControl
{
    public TimerNodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}

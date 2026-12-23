using System.Windows.Controls;

namespace Demo.Views.Workflow;

public partial class EnumSelectorNodeView : UserControl
{
    public EnumSelectorNodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}

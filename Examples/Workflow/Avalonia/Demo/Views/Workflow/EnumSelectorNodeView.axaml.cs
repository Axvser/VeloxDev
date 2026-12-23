using Avalonia.Controls;

namespace Demo;

public partial class EnumSelectorNodeView : UserControl
{
    public EnumSelectorNodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}

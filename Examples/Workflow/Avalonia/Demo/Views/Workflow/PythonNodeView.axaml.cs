using Avalonia.Controls;

namespace Demo;

public partial class PythonNodeView : UserControl
{
    public PythonNodeView()
    {
        InitializeComponent();
        AgentSelectionVisual.Attach(this);
        NodeSelectionVisual.Attach(this);
    }
}

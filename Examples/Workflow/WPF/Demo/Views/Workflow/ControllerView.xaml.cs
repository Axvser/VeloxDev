using System.Windows.Controls;

namespace Demo.Views.Workflow
{
    public partial class ControllerView : UserControl
    {
        public ControllerView()
        {
            InitializeComponent();
            AgentSelectionVisual.Attach(this);
            NodeSelectionVisual.Attach(this);
        }
    }
}

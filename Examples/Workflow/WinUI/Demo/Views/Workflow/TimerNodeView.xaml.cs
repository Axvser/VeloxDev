using Microsoft.UI.Xaml.Controls;

namespace Demo.Views;

public sealed partial class TimerNodeView : UserControl
{
    public TimerNodeView()
    {
        InitializeComponent();
        NodeSelectionVisual.Attach(this);
    }
}

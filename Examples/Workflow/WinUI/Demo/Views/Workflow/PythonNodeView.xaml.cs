using Microsoft.UI.Xaml.Controls;

namespace Demo.Views;

public sealed partial class PythonNodeView : UserControl
{
    public PythonNodeView()
    {
        InitializeComponent();
        NodeSelectionVisual.Attach(this);
    }
}

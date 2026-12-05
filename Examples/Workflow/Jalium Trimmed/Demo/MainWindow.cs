using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using Demo.Views;

namespace Demo;

/// <summary>The trimmed demo's host window: one workflow view on the dark surface.</summary>
public class MainWindow : Window
{
    public MainWindow()
    {
        Title = "VeloxDev Workflow - Jalium Trimmed";
        Width = 1100d;
        Height = 720d;
        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E));
        Content = new MainView();
    }
}

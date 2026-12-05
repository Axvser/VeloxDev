// VeloxDev customization: Customize the connector shape or colors; keep WorkflowSlotConnectionBehavior
// enabled for interactive links.
using Jalium.UI.Controls;
using Jalium.UI.Media;
using Jalium.UI.Shapes;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace Demo.Views.Workflow;

/// <summary>
/// A workflow port glyph built in code: one filled ellipse whose colors come from the template symbols,
/// with the connection gesture supplied by <see cref="WorkflowSlotConnectionBehavior"/>.
/// </summary>
public class SlotView : UserControl
{
    public SlotView()
    {
        Background = ParseBrush("#01000000");
        Content = new Ellipse
        {
            Fill = ParseBrush("#DD1E1E1E"),
            Stroke = ParseBrush("#FFFFFFFF"),
            StrokeThickness = 1.5d,
            Stretch = Stretch.Fill,
        };

        WorkflowSlotConnectionBehavior.SetIsEnabled(this, true);
    }

    private static Brush ParseBrush(string text)
        => ColorConverter.ConvertFromString(text) is Color color
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);
}

// VeloxDev customization: Customize the connector shape or colors; keep WorkflowSlotConnectionBehavior
// enabled for interactive links.
using Jalium.UI.Controls;
using Jalium.UI.Media;
using Jalium.UI.Shapes;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace TemplateNamespace;

/// <summary>
/// A workflow port glyph built in code: one filled ellipse whose colors come from the template symbols,
/// with the connection gesture supplied by <see cref="WorkflowSlotConnectionBehavior"/>.
/// </summary>
public class TemplateClass : UserControl
{
    public TemplateClass()
    {
        Background = ParseBrush("TemplateSlotBackground");
        Content = new Ellipse
        {
            Fill = ParseBrush("TemplateSlotColor"),
            Stroke = ParseBrush("TemplateSlotBorderColor"),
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

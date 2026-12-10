// VeloxDev customization: The surface is built here; its wiring lives in WorkflowSurfaceBehavior.
// Generate the sibling views first, then update the type names below if you renamed them.
using System;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace TemplateNamespace;

/// <summary>
/// A workflow surface built in code: a scrollable canvas whose pooled node and link views are created
/// from <see cref="DataTemplate"/>s, with the grid decorator and minimap supplied by the other item templates.
/// </summary>
/// <remarks>
/// The attached properties on <see cref="WorkflowSurfaceBehavior"/> carry the surface wiring; this class only
/// builds the element tree, registers the named parts the behavior resolves, and hands the pool its source
/// and selector. Customize the layout or the color symbols here.
/// </remarks>
public class TemplateClass : UserControl
{
    /// <summary>The world-to-view translation the pooled node and link views follow.</summary>
    public static readonly DependencyProperty CanvasTransformProperty = WorkflowSurfaceBehavior.CanvasTransformProperty;

    /// <summary>The world-to-view translation the pooled node and link views follow.</summary>
    public Transform? CanvasTransform => GetValue(CanvasTransformProperty) as Transform;

    private readonly Canvas _canvas;
    private readonly DataTemplate _nodeTemplate;
    private readonly DataTemplate _linkTemplate;
    private readonly TemplateSelector _selector;

    public TemplateClass()
    {
        var surfaceBorder = new Border
        {
            Background = ParseBrush("TemplateSurfaceBackground"),
            BorderBrush = ParseBrush("TemplateSurfaceBorderBrush"),
            BorderThickness = new Thickness(TemplateSurfaceBorderThickness),
            CornerRadius = new CornerRadius(TemplateSurfaceCornerRadius),
        };

        var gridDecorator = new GridDecorator();

        _canvas = new Canvas
        {
            Background = new SolidColorBrush(Colors.Transparent),
        };

        var scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            PanningMode = PanningMode.None,
            Content = _canvas,
        };

        gridDecorator.Children.Add(scrollViewer);
        surfaceBorder.Child = gridDecorator;

#if (includeMinimap)
        var minimap = new MinimapOverlay
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ScrollViewerName = "PART_ScrollViewer",
        };
#endif

        var root = new Grid();
        root.Children.Add(surfaceBorder);
#if (includeMinimap)
        root.Children.Add(minimap);
#endif
        Content = root;

        var scope = new NameScope();
        NameScope.SetNameScope(this, scope);
        RegisterName("PART_SurfaceBorder", surfaceBorder);
        RegisterName("PART_GridDecorator", gridDecorator);
        RegisterName("PART_ScrollViewer", scrollViewer);
        RegisterName("PART_Canvas", _canvas);
#if (includeMinimap)
        RegisterName("PART_MinimapOverlay", minimap);
#endif

        WorkflowSurfaceBehavior.SetIsEnabled(this, true);
        WorkflowSurfaceBehavior.SetZoomEnabled(this, true);
        WorkflowSurfaceBehavior.SetScrollViewerName(this, "PART_ScrollViewer");
        WorkflowSurfaceBehavior.SetCanvasName(this, "PART_Canvas");
        WorkflowSurfaceBehavior.SetGridDecoratorName(this, "PART_GridDecorator");
        WorkflowSurfaceBehavior.SetPointerPressSourceName(this, "PART_SurfaceBorder");
#if (includeMinimap)
        WorkflowSurfaceBehavior.SetMinimapOverlayName(this, "PART_MinimapOverlay");
#endif
#if (includeLinkMenu)
        WorkflowSurfaceBehavior.SetLinkMenuKey(this, "LinkContextMenu");
#endif

        _nodeTemplate = new DataTemplate();
        _nodeTemplate.SetVisualTree(() => new NodeView());
        _linkTemplate = new DataTemplate();
        _linkTemplate.SetVisualTree(() => new LinkView());
        _selector = new TemplateSelector
        {
            NodeTemplate = _nodeTemplate,
            LinkTemplate = _linkTemplate,
        };
#if (includeSlotTemplate)
        var slotTemplate = new DataTemplate();
        slotTemplate.SetVisualTree(() => new SlotView());
        _selector.SlotTemplate = slotTemplate;
#endif
        ViewPool.SetTemplateSelector(_canvas, _selector);

        // The surface behavior resolves its selector from this fixed resource key as well.
        Resources[WorkflowSurfaceBehavior.TemplateSelectorKey] = _selector;

        // The template ships an empty menu; add entries to this instance in your own project.
#if (includeLinkMenu)
        Resources["LinkContextMenu"] = new ContextMenu();
#endif

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        var source = e.NewValue is ITreeComponent tree ? tree.GetHelper().VisibleItems : null;
        ViewPool.SetItemsSource(_canvas, source);
        PushCanvasTransform();
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.Property == CanvasTransformProperty)
        {
            PushCanvasTransform();
        }
    }

    // The pooled views are children of the canvas, so the surface pushes one shared transform to them.
    private void PushCanvasTransform()
    {
        if (_canvas is null)
        {
            return;
        }

        var transform = CanvasTransform;
        foreach (var child in _canvas.Children)
        {
            if (child is FrameworkElement view)
            {
                view.RenderTransform = transform;
            }
        }
    }

    private static Brush ParseBrush(string text)
        => ColorConverter.ConvertFromString(text) is Color color
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);
}

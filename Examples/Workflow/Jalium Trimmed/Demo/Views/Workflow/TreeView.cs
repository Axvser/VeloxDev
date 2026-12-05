// VeloxDev customization: The surface is built here; its wiring lives in WorkflowSurfaceBehavior.
// This demo adds the canvas-info HUD, the link menu entry and the host's key/wheel policy.
using System;
using System.Reflection;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace Demo.Views.Workflow;

/// <summary>
/// The demo's workflow surface: the code-first template plus the canvas-info HUD, the link menu's Delete
/// entry, and the host-level Ctrl+Z/Y and Shift+wheel policy.
/// </summary>
public class TreeView : UserControl
{
    /// <summary>The world-to-view translation the pooled node and link views follow.</summary>
    public static readonly DependencyProperty CanvasTransformProperty = WorkflowSurfaceBehavior.CanvasTransformProperty;

    /// <summary>The world-to-view translation the pooled node and link views follow.</summary>
    public Transform? CanvasTransform => GetValue(CanvasTransformProperty) as Transform;

    private readonly Canvas _canvas;
    private readonly Border _surfaceBorder;
    private readonly GridDecorator _gridDecorator;
    private readonly InfoOverlay _hud;
    private ITreeComponent? _tree;
    private IInputEvents? _events;

    public TreeView()
    {
        _surfaceBorder = new Border
        {
            Background = ParseBrush("#1E1E1E"),
            BorderBrush = ParseBrush("#33FFFFFF"),
            BorderThickness = new Thickness(1d),
            CornerRadius = new CornerRadius(3d),
        };

        _gridDecorator = new GridDecorator();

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

        _gridDecorator.Children.Add(scrollViewer);
        _surfaceBorder.Child = _gridDecorator;

        var minimap = new MinimapOverlay
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ScrollViewerName = "PART_ScrollViewer",
        };

        _hud = new InfoOverlay
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(46d, 0d, 0d, 12d),
        };

        var root = new Grid();
        root.Children.Add(_surfaceBorder);
        root.Children.Add(minimap);
        root.Children.Add(_hud);
        Content = root;

        var scope = new NameScope();
        NameScope.SetNameScope(this, scope);
        RegisterName("PART_SurfaceBorder", _surfaceBorder);
        RegisterName("PART_GridDecorator", _gridDecorator);
        RegisterName("PART_ScrollViewer", scrollViewer);
        RegisterName("PART_Canvas", _canvas);
        RegisterName("PART_MinimapOverlay", minimap);

        WorkflowSurfaceBehavior.SetIsEnabled(this, true);
        WorkflowSurfaceBehavior.SetZoomEnabled(this, true);
        WorkflowSurfaceBehavior.SetScrollViewerName(this, "PART_ScrollViewer");
        WorkflowSurfaceBehavior.SetCanvasName(this, "PART_Canvas");
        WorkflowSurfaceBehavior.SetGridDecoratorName(this, "PART_GridDecorator");
        WorkflowSurfaceBehavior.SetPointerPressSourceName(this, "PART_SurfaceBorder");
        WorkflowSurfaceBehavior.SetMinimapOverlayName(this, "PART_MinimapOverlay");
        WorkflowSurfaceBehavior.SetLinkMenuKey(this, "LinkContextMenu");

        var nodeTemplate = new DataTemplate();
        nodeTemplate.SetVisualTree(() => new NodeView());
        var linkTemplate = new DataTemplate();
        linkTemplate.SetVisualTree(() => new LinkView());
        var selector = new TemplateSelector
        {
            NodeTemplate = nodeTemplate,
            LinkTemplate = linkTemplate,
        };
        ViewPool.SetTemplateSelector(_canvas, selector);

        // The surface behavior resolves its selector from this fixed resource key as well.
        Resources[WorkflowSurfaceBehavior.TemplateSelectorKey] = selector;
        Resources["LinkContextMenu"] = CreateLinkMenu();

        _gridDecorator.OffsetsChanged += (_, _) => SyncHud();
        _surfaceBorder.SizeChanged += (_, _) => SyncHud();
        DataContextChanged += OnDataContextChanged;
    }

    // The menu's DataContext is set to the pressed link by the surface behavior, so its entry command is
    // resolved when the menu opens rather than bound once.
    private static ContextMenu CreateLinkMenu()
    {
        var menu = new ContextMenu();
        var delete = new MenuItem { Header = "Delete" };
        menu.Items.Add(delete);
        menu.Opened += (_, _) =>
        {
            var command = menu.DataContext is { } link ? ReadMember(link, "DeleteCommand") : null;
            typeof(MenuItem).GetProperty("Command")?.SetValue(delete, command);
        };
        return menu;
    }

    private void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        Unwire();

        if (e.NewValue is not ITreeComponent tree)
        {
            ViewPool.SetItemsSource(_canvas, null);
            _hud.WorkflowTree = null;
            return;
        }

        _tree = tree;
        ViewPool.SetItemsSource(_canvas, tree.GetHelper().VisibleItems);
        _hud.WorkflowTree = tree;
        SyncHud();

        if (tree.GetHelper() is IInputEvents events)
        {
            _events = events;
            events.Input.KeyDown += OnKeyDown;
            events.Input.PointerWheelChanged += OnWheel;
        }

        PushCanvasTransform();
    }

    private void Unwire()
    {
        if (_events is not null)
        {
            _events.Input.KeyDown -= OnKeyDown;
            _events.Input.PointerWheelChanged -= OnWheel;
            _events = null;
        }

        _tree = null;
    }

    // VeloxDev customization: 撤销/重做是宿主的 —— 库只把按键路由过来，撤什么由这里写。
    // 拖动节点按 Ctrl+Z 不会撤那次移动：Move / SetAnchor / SetSize 按设计不入栈。
    private void OnKeyDown(object? sender, KeyDownEventArgs e)
    {
        if (!e.Modifiers.HasFlag(InputModifiers.Control) || _tree is not { } tree) return;

        var redo = e.Modifiers.HasFlag(InputModifiers.Shift);
        if (e.Key == InputKey.Z && !redo) tree.UndoCommand.Execute(null);
        else if (e.Key == InputKey.Y || (e.Key == InputKey.Z && redo)) tree.RedoCommand.Execute(null);
        else return;

        e.Handle.PreventDefault = true;
    }

    // VeloxDev customization: 画布滚轮由适配器整笔接管，这里是唯一能改写它去哪的机会。
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.Modifiers.HasFlag(InputModifiers.Shift) || _tree is not { } tree) return;

        e.Handle.PreventDefault = true;
        WorkflowInput.For(tree).Scroller?.ScrollBy(-e.DeltaY, 0d);
    }

    private void SyncHud()
    {
        _hud.ScrollOffsetX = _gridDecorator.ScrollOffsetX;
        _hud.ScrollOffsetY = _gridDecorator.ScrollOffsetY;
        _hud.ContentOffsetX = _gridDecorator.ContentOffsetX;
        _hud.ContentOffsetY = _gridDecorator.ContentOffsetY;
        _hud.ViewportWidth = _surfaceBorder.ActualWidth;
        _hud.ViewportHeight = _surfaceBorder.ActualHeight;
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

    private static object? ReadMember(object target, string name)
        => target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);

    private static Brush ParseBrush(string text)
        => ColorConverter.ConvertFromString(text) is Color color
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);
}

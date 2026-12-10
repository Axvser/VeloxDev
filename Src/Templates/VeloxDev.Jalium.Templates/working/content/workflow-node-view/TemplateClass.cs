// VeloxDev customization: Customize the node content; keep PART_* names synchronized with WorkflowSlotLayoutBehavior.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace TemplateNamespace;

/// <summary>
/// A workflow node card built in code: a design-size card scaled by a <see cref="Viewbox"/>, with the input
/// port on the left and the conditional output ports listed on the right.
/// </summary>
/// <remarks>
/// The view reads its model from <see cref="FrameworkElement.DataContext"/> and updates the controls directly;
/// no markup binding is involved. The slot-layout behavior measures the named port controls and writes
/// <c>slot.Anchor</c>, so their names must stay in step with its attached properties.
/// </remarks>
[UnconditionalSuppressMessage("Trimming", "IL2111", Justification = "ILLink.Descriptors.xml preserves Jalium.UI.Controls.VirtualizingStackPanel's public parameterless constructor.")]
[UnconditionalSuppressMessage("Trimming", "IL2110", Justification = "The only ItemsPanelTemplate.PanelType is VirtualizingStackPanel, preserved by ILLink.Descriptors.xml and the constructor's DynamicDependency.")]
public class TemplateClass : UserControl
{
    private readonly TextBlock _title;
    private readonly SlotView _inputSlot;
    private readonly ItemsControl _outputSlots;
    private INodeComponent? _node;
    private PropertyChangedEventHandler? _modelChanged;

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(VirtualizingStackPanel))]
    public TemplateClass()
    {
        var card = new Border
        {
            Background = ParseBrush("TemplateNodeBackground"),
            BorderBrush = ParseBrush("TemplateNodeBorderBrush"),
            BorderThickness = new Thickness(TemplateNodeBorderThickness),
            CornerRadius = new CornerRadius(TemplateNodeCornerRadius),
        };
        Grid.SetRowSpan(card, 2);

        _title = new TextBlock
        {
            Foreground = ParseBrush("TemplateNodeForeground"),
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12d, 0d, 12d, 0d),
        };

        var titleBar = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
        };
        Grid.SetRow(titleBar, 0);
        titleBar.Children.Add(_title);
        WorkflowNodeDragBehavior.SetCoordinateHostName(titleBar, "PART_Canvas");
        WorkflowNodeDragBehavior.SetIsEnabled(titleBar, true);

        _inputSlot = new SlotView
        {
            Width = 18d,
            Height = 18d,
            Margin = new Thickness(2d, 0d, 0d, 0d),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var inputHost = new Grid { ClipToBounds = false };
        Grid.SetRow(inputHost, 1);
        Panel.SetZIndex(inputHost, 6);
        inputHost.Children.Add(_inputSlot);

        _outputSlots = new ItemsControl
        {
            Margin = new Thickness(12d, 6d, 12d, 6d),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(_outputSlots, 1);

        var itemsPanel = new ItemsPanelTemplate();
        itemsPanel.SetVisualTree(() => new VirtualizingStackPanel());
        _outputSlots.ItemsPanel = itemsPanel;

        var itemTemplate = new DataTemplate();
        itemTemplate.SetVisualTree(() => new OutputSlotView());
        _outputSlots.ItemTemplate = itemTemplate;

        var design = new Grid
        {
            Width = TemplateNodeDesignWidthd,
            Height = TemplateNodeDesignHeightd,
            ClipToBounds = false,
        };
        design.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36d) });
        design.RowDefinitions.Add(new RowDefinition { Height = GridLength.Star });
        design.Children.Add(card);
        design.Children.Add(titleBar);
        design.Children.Add(inputHost);
        design.Children.Add(_outputSlots);

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            ClipToBounds = false,
            Child = design,
        };
        Content = viewbox;
        ClipToBounds = false;

        var scope = new NameScope();
        NameScope.SetNameScope(this, scope);
        RegisterName("PART_InputSlot", _inputSlot);
        RegisterName("PART_OutputSlots", _outputSlots);

        WorkflowSlotLayoutBehavior.SetIsEnabled(this, true);
        WorkflowSlotLayoutBehavior.SetSlotNames(this, "PART_InputSlot");
        WorkflowSlotLayoutBehavior.SetSlotEnumeratorNames(this, "PART_OutputSlots");
        WorkflowSlotLayoutBehavior.SetCoordinateHostName(this, "PART_Canvas");

        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => ApplyCanvasTransform();
    }

    private void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        Unhook();

        if (e.NewValue is not INodeComponent node)
        {
            _title.Text = string.Empty;
            _inputSlot.DataContext = null;
            _outputSlots.ItemsSource = null;
            return;
        }

        _node = node;
        _modelChanged = OnNodeChanged;
        node.PropertyChanged += _modelChanged;

        _title.Text = ReadMember(node, "Name") as string ?? string.Empty;
        UpdateSlots();
        ApplyGeometry();
        ApplyCanvasTransform();
    }

    private void Unhook()
    {
        if (_node is not null && _modelChanged is not null)
        {
            _node.PropertyChanged -= _modelChanged;
        }

        _node = null;
        _modelChanged = null;
    }

    private void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(INodeComponent.Anchor):
            case nameof(INodeComponent.Size):
                ApplyGeometry();
                break;
            case "Name":
                _title.Text = ReadMember(_node!, "Name") as string ?? string.Empty;
                break;
            case "InputSlot":
            case "OutputSlots":
                UpdateSlots();
                break;
        }

        ApplyCanvasTransform();
    }

    // The standard node exposes one non-conditional input and any number of conditional output
    // enumerators. Read both through Core's interfaces: reflection over the ViewModel loses its
    // metadata under trimming, which leaves the input port unbound and the drop cannot connect.
    private void UpdateSlots()
    {
        if (_node is not { } node)
        {
            _inputSlot.DataContext = null;
            _outputSlots.ItemsSource = null;
            return;
        }

        var conditional = new HashSet<ISlotComponent>();
        var outputs = new List<IConditionalSlot>();
        if (node.GetHelper() is IConditionalSlotProviders providers)
        {
            foreach (var provider in providers.Providers)
            {
                foreach (var item in provider.Slots)
                {
                    conditional.Add(item.Slot);
                }

                outputs.AddRange(provider.Slots);
            }
        }

        _outputSlots.ItemsSource = outputs.Count == 0 ? null : outputs;

        ISlotComponent? input = null;
        foreach (var slot in node.Slots)
        {
            if (!conditional.Contains(slot))
            {
                input = slot;
                break;
            }
        }

        _inputSlot.DataContext = input;
    }

    private void ApplyGeometry()
    {
        if (_node is not { } node)
        {
            return;
        }

        Width = node.Size.Width;
        Height = node.Size.Height;
        Canvas.SetLeft(this, node.Anchor.Horizontal);
        Canvas.SetTop(this, node.Anchor.Vertical);
        Panel.SetZIndex(this, node.Anchor.Layer);
    }

    // The surface re-exposes its attached canvas transform as a plain CLR property; walk up to it and copy
    // the value. The surface also pushes later changes to every pooled view.
    private void ApplyCanvasTransform()
    {
        for (var current = VisualTreeHelper.GetParent(this); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement host
                && WorkflowSurfaceBehavior.GetCanvasTransform(host) is Transform transform)
            {
                RenderTransform = transform;
                return;
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reads the display name of the node ViewModel; a trimmed host must preserve that public property (the demo does so in ILLink.Descriptors.xml).")]
    private static object? ReadMember(object? target, string name)
        => target?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);

    private static Brush ParseBrush(string text)
        => ColorConverter.ConvertFromString(text) is Color color
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);

    // One row of the conditional output-slot list: the selector label plus the port glyph for its slot.
    private sealed class OutputSlotView : UserControl
    {
        private readonly TextBlock _label;
        private readonly SlotView _slot;

        public OutputSlotView()
        {
            _label = new TextBlock
            {
                Foreground = ParseBrush("TemplateNodeForeground"),
                Margin = new Thickness(0d, 0d, 10d, 0d),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _slot = new SlotView
            {
                Width = 14d,
                Height = 14d,
                Margin = new Thickness(0d),
            };

            var row = new Grid
            {
                Margin = new Thickness(0d, 3d, 0d, 3d),
                ClipToBounds = false,
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Star });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(_label);
            row.Children.Add(_slot);
            Grid.SetColumn(_slot, 1);
            Content = row;

            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is IConditionalSlot conditional)
            {
                _label.Text = conditional.Name;
                _slot.DataContext = conditional.Slot;
            }
            else
            {
                _label.Text = string.Empty;
                _slot.DataContext = null;
            }
        }
    }
}

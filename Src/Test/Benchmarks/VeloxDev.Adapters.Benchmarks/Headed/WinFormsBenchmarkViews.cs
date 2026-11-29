extern alias wf;

using System.ComponentModel;
using System.Drawing;
using VeloxDev.WorkflowSystem;
using Easel;
using Easel.Visuals;
using WfControls = Easel.Visuals.Controls;
using WfSlotLayout = wf::VeloxDev.WorkflowSystem.AttachedBehaviors.WorkflowSlotLayoutBehavior;
using WfThickness = Easel.Controls.Thickness;

namespace VeloxDev.Adapters.Benchmarks.Headed;

// 刻意做小：一张边框 + 一段文字；锚点与尺寸走真实的模型通知。
internal sealed class WinFormsBenchmarkNodeView : WfControls.Border
{
    private INodeComponent? _node;

    public WinFormsBenchmarkNodeView()
    {
        Width = 160d;
        Height = 90d;
        Background = Color.FromArgb(0x31, 0x3A, 0x4A);
        BorderBrush = Color.FromArgb(0x5B, 0x6B, 0x82);
        BorderThickness = new WfThickness(1f);
        Add(new WfControls.TextBlock
        {
            Text = "node",
            Foreground = Color.White,
            Margin = new WfThickness(8f),
        });

        // 与发布模板一致：节点视图根挂槽测量行为。泄漏探针依赖这条订阅。
        WfSlotLayout.SetIsEnabled(this, true);
        WfSlotLayout.SetSlotNames(this, "PART_InputSlot");
        WfSlotLayout.SetSlotEnumeratorNames(this, "PART_OutputSlots");
        WfSlotLayout.SetCoordinateHostName(this, "PART_Canvas");
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (ReferenceEquals(e.Property, DataContextProperty))
        {
            Bind(DataContext as INodeComponent);
        }
    }

    private void Bind(INodeComponent? node)
    {
        if (ReferenceEquals(_node, node))
        {
            return;
        }

        if (_node is not null)
        {
            _node.PropertyChanged -= OnNodePropertyChanged;
        }

        _node = node;
        if (node is not null)
        {
            node.PropertyChanged += OnNodePropertyChanged;
        }

        Apply();
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(INodeComponent.Anchor) or nameof(INodeComponent.Size))
        {
            Apply();
        }
    }

    private void Apply()
    {
        if (_node is null)
        {
            Width = 1d;
            Height = 1d;
            return;
        }

        Width = Math.Max(1d, _node.Size.Width);
        Height = Math.Max(1d, _node.Size.Height);
        WfControls.Canvas.SetLeft(this, _node.Anchor.Horizontal);
        WfControls.Canvas.SetTop(this, _node.Anchor.Vertical);
    }
}

// 连线只做 1×1 占位：管线基准量的是池记账，不是曲线绘制。
internal sealed class WinFormsBenchmarkLinkView : WfControls.Border
{
    public WinFormsBenchmarkLinkView()
    {
        Width = 1d;
        Height = 1d;
        Background = Color.FromArgb(0x4A, 0x6A, 0x9A);
        IsHitTestVisible = false;
    }
}

// WinForms 的视图工厂直接返回元素，选择器按运行时类型二选一。
internal sealed class WinFormsBenchmarkTemplateSelector : VisualTemplateSelector
{
    public override VisualElement? SelectTemplate(object? item)
        => item switch
        {
            INodeComponent => new WinFormsBenchmarkNodeView(),
            ILinkComponent => new WinFormsBenchmarkLinkView(),
            _ => null,
        };
}

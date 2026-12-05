using System;
using System.ComponentModel;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;

namespace Demo.Views.Workflow;

/// <summary>
/// Realtime floating-text info layer for the node-editor surface (a "decorator layer" like the minimap
/// overlay, but a passive HUD): a translucent rounded panel showing canvas actual size, the current visible
/// viewport (canvas + world), zoom/origin and the visible node/link elements materialized by the Core
/// virtualization (<see cref="ITreeHelper.VisibleItems"/>).
/// </summary>
/// <remarks>
/// <para>
/// The panel is built in the constructor; this file is both its markup and its data side. It repaints from the
/// Core model (Layout / helper VisibleItems / Nodes / Links) plus the scroll/viewport numbers fed in as
/// <see cref="ScrollOffsetXProperty"/> and friends — the same feed the minimap overlay consumes.
/// </para>
/// <para>
/// The small 复制 button copies the current multi-line info to the clipboard for debugging.
/// </para>
/// </remarks>
public sealed class InfoOverlay : Border
{
    /// <summary>The tree this HUD reports on.</summary>
    public static readonly DependencyProperty WorkflowTreeProperty = DependencyProperty.Register(
        "WorkflowTree", typeof(ITreeComponent), typeof(InfoOverlay), new PropertyMetadata(null, OnTreeChanged));

    /// <summary>The surface scroll viewer's horizontal offset.</summary>
    public static readonly DependencyProperty ScrollOffsetXProperty = DependencyProperty.Register(
        "ScrollOffsetX", typeof(double), typeof(InfoOverlay), new PropertyMetadata(0.0, OnVisualChanged));

    /// <summary>The surface scroll viewer's vertical offset.</summary>
    public static readonly DependencyProperty ScrollOffsetYProperty = DependencyProperty.Register(
        "ScrollOffsetY", typeof(double), typeof(InfoOverlay), new PropertyMetadata(0.0, OnVisualChanged));

    /// <summary>The world origin's horizontal position, excluding any ruler reserve.</summary>
    public static readonly DependencyProperty ContentOffsetXProperty = DependencyProperty.Register(
        "ContentOffsetX", typeof(double), typeof(InfoOverlay), new PropertyMetadata(0.0, OnVisualChanged));

    /// <summary>The world origin's vertical position, excluding any ruler reserve.</summary>
    public static readonly DependencyProperty ContentOffsetYProperty = DependencyProperty.Register(
        "ContentOffsetY", typeof(double), typeof(InfoOverlay), new PropertyMetadata(0.0, OnVisualChanged));

    /// <summary>The measured viewport width.</summary>
    public static readonly DependencyProperty ViewportWidthProperty = DependencyProperty.Register(
        "ViewportWidth", typeof(double), typeof(InfoOverlay), new PropertyMetadata(0.0, OnVisualChanged));

    /// <summary>The measured viewport height.</summary>
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        "ViewportHeight", typeof(double), typeof(InfoOverlay), new PropertyMetadata(0.0, OnVisualChanged));

    /// <summary>The tree this HUD reports on.</summary>
    public ITreeComponent? WorkflowTree { get => (ITreeComponent?)GetValue(WorkflowTreeProperty); set => SetValue(WorkflowTreeProperty, value); }

    /// <summary>The surface scroll viewer's horizontal offset.</summary>
    public double ScrollOffsetX { get => (double)(GetValue(ScrollOffsetXProperty) ?? 0.0); set => SetValue(ScrollOffsetXProperty, value); }

    /// <summary>The surface scroll viewer's vertical offset.</summary>
    public double ScrollOffsetY { get => (double)(GetValue(ScrollOffsetYProperty) ?? 0.0); set => SetValue(ScrollOffsetYProperty, value); }

    /// <summary>The world origin's horizontal position, excluding any ruler reserve.</summary>
    public double ContentOffsetX { get => (double)(GetValue(ContentOffsetXProperty) ?? 0.0); set => SetValue(ContentOffsetXProperty, value); }

    /// <summary>The world origin's vertical position, excluding any ruler reserve.</summary>
    public double ContentOffsetY { get => (double)(GetValue(ContentOffsetYProperty) ?? 0.0); set => SetValue(ContentOffsetYProperty, value); }

    /// <summary>The measured viewport width.</summary>
    public double ViewportWidth { get => (double)(GetValue(ViewportWidthProperty) ?? 0.0); set => SetValue(ViewportWidthProperty, value); }

    /// <summary>The measured viewport height.</summary>
    public double ViewportHeight { get => (double)(GetValue(ViewportHeightProperty) ?? 0.0); set => SetValue(ViewportHeightProperty, value); }

    private readonly TextBlock[] _lines;
    private readonly Button _copyButton;
    private ITreeComponent? _tree;
    private string _copyText = "";

    public InfoOverlay()
    {
        Background = CreateBrush("#E612151B");
        BorderBrush = CreateBrush("#CC8EA3B8");
        BorderThickness = new Thickness(1d);
        CornerRadius = new CornerRadius(6d);

        var stack = new StackPanel
        {
            Spacing = 2d,
            Margin = new Thickness(12d, 10d, 56d, 10d),
            IsHitTestVisible = false,
        };

        _lines = new TextBlock[6];
        for (var i = 0; i < _lines.Length; i++)
        {
            var line = new TextBlock
            {
                Foreground = CreateBrush("#DDE4EA"),
                FontSize = 12d,
            };
            _lines[i] = line;
            stack.Children.Add(line);
        }

        _copyButton = new Button
        {
            Content = "复制",
            FontSize = 11d,
            Background = CreateBrush("#1E3A5F"),
            Foreground = CreateBrush("#7EC8FF"),
            BorderBrush = CreateBrush("#7EC8FF"),
            BorderThickness = new Thickness(1d),
            Padding = new Thickness(8d, 2d, 8d, 2d),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0d, 0d, 8d, 8d),
        };
        _copyButton.Click += (_, _) =>
        {
            Clipboard.SetText(_copyText);
            _copyButton.Content = "已复制";
        };

        var panel = new Grid();
        panel.Children.Add(stack);
        panel.Children.Add(_copyButton);
        Child = panel;
    }

    private static SolidColorBrush CreateBrush(string hex)
        => ColorConverter.ConvertFromString(hex) is Color color
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InfoOverlay overlay)
        {
            overlay.Refresh();
        }
    }

    private static void OnTreeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not InfoOverlay overlay)
        {
            return;
        }

        overlay.UnsubscribeTree();
        overlay._tree = (ITreeComponent?)e.NewValue;
        overlay.SubscribeTree();
        overlay.Refresh();
    }

    private void SubscribeTree()
    {
        if (_tree is null)
        {
            return;
        }

        if (_tree.Layout is INotifyPropertyChanged layout)
        {
            layout.PropertyChanged += OnModelChanged;
        }

        _tree.Nodes.CollectionChanged += OnModelChanged;
        _tree.Links.CollectionChanged += OnModelChanged;
        _tree.GetHelper().VisibleItems.CollectionChanged += OnModelChanged;
    }

    private void UnsubscribeTree()
    {
        if (_tree is null)
        {
            return;
        }

        if (_tree.Layout is INotifyPropertyChanged layout)
        {
            layout.PropertyChanged -= OnModelChanged;
        }

        _tree.Nodes.CollectionChanged -= OnModelChanged;
        _tree.Links.CollectionChanged -= OnModelChanged;
        _tree.GetHelper().VisibleItems.CollectionChanged -= OnModelChanged;
    }

    private void OnModelChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>Recomputes the display lines + copy text from the current model/scroll state.</summary>
    public void Refresh()
    {
        string[] lines = BuildLines();
        var targets = _lines;

        for (int i = 0; i < targets.Length; i++)
        {
            targets[i].Text = i < lines.Length ? lines[i] : string.Empty;
        }

        _copyText = string.Join(Environment.NewLine, lines);
        _copyButton.Content = "复制";
    }

    private string[] BuildLines()
    {
        if (_tree is null)
        {
            return ["VeloxDev Workflow — 未绑定画布"];
        }

        var layout = _tree.Layout;
        var actual = layout.ActualSize;
        double ox = ContentOffsetX, oy = ContentOffsetY;
        double sx = ScrollOffsetX, sy = ScrollOffsetY;
        double vw = ViewportWidth, vh = ViewportHeight;
        double wx = sx - ox, wy = sy - oy; // world = canvas − origin

        double scale = layout.Scale.Horizontal;
        double zoomPercent = scale > 0 ? 100.0 / scale : 100.0;

        int totalNodes = _tree.Nodes.Count;
        int totalLinks = _tree.Links.Count;
        int visibleNodes = 0;
        int visibleLinks = 0;
        var virtualLink = _tree.VirtualLink;
        foreach (var item in _tree.GetHelper().VisibleItems)
        {
            if (item is INodeComponent)
            {
                visibleNodes++;
            }
            else if (item is ILinkComponent link && !ReferenceEquals(link, virtualLink))
            {
                visibleLinks++;
            }
        }

        return
        [
            "画布 " + Fmt(actual.Width) + " × " + Fmt(actual.Height),
            "视口(画布) " + Fmt(sx) + ", " + Fmt(sy) + "  " + Fmt(vw) + "×" + Fmt(vh),
            "视口(世界) " + Fmt(wx) + ", " + Fmt(wy) + "  " + Fmt(vw) + "×" + Fmt(vh),
            "缩放 " + Math.Round(zoomPercent).ToString() + "%  ·  Scale " + scale.ToString("0.00"),
            "原点 " + Fmt(ox) + ", " + Fmt(oy),
            "元素 节点 " + visibleNodes + "/" + totalNodes + " · 连线 " + visibleLinks + "/" + totalLinks,
        ];
    }

    private static string Fmt(double value)
    {
        double abs = Math.Abs(value);
        if (abs < 10000) return Math.Round(value).ToString();
        if (abs < 1000000) return Math.Round(value / 1000.0, 1).ToString() + "K";
        return Math.Round(value / 1000000.0, 1).ToString() + "M";
    }
}

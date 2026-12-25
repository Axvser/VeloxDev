using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Easel;
using Easel.Visuals;
using VisualButton = Easel.Visuals.Controls.Button;
using DrawingPen = System.Drawing.Pen;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>Realtime canvas-info HUD drawn by the visual backend inside the workflow tree.</summary>
/// <remarks>
/// The surface feeds the scroll/content offsets and the current visual zoom; the HUD reads the Core tree for actual size and
/// visible counts. The text area is hit-test transparent so drags fall through; the built-in copy button is the
/// only interactive region.
/// </remarks>
public sealed class WorkflowInfoOverlay : VisualElement
{
    private const int LineCount = 6;
    // 单行最长约 80 字符；固定缓冲区按行复用，只写不分配。
    private const int LineCapacity = 128;
    private const string NoTreeLine = "VeloxDev Workflow — 未绑定画布";

    private static readonly Font InfoFont = new("Segoe UI", 12f, GraphicsUnit.Pixel);

    // GDI+ 对象按进程共享：HUD 每帧重绘，逐帧 new/Dispose 是纯 GC 与句柄开销。
    private static readonly SolidBrush InfoBackground = new(Color.FromArgb(0xE6, 0x12, 0x15, 0x1B));
    private static readonly DrawingPen InfoBorder = new(Color.FromArgb(0xCC, 0x8E, 0xA3, 0xB8), 1f);
    private static readonly SolidBrush InfoText = new(Color.FromArgb(0xDD, 0xE4, 0xEA));
    private static readonly StringFormat InfoFormat = new()
    {
        Alignment = StringAlignment.Near,
        LineAlignment = StringAlignment.Near,
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap,
    };

    /// <summary>The horizontal scroll offset, in surface pixels.</summary>
    public static readonly DependencyProperty ScrollOffsetXProperty = DependencyProperty.Register(
        nameof(ScrollOffsetX), typeof(double), typeof(WorkflowInfoOverlay),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The vertical scroll offset, in surface pixels.</summary>
    public static readonly DependencyProperty ScrollOffsetYProperty = DependencyProperty.Register(
        nameof(ScrollOffsetY), typeof(double), typeof(WorkflowInfoOverlay),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The horizontal content offset (canvas layout origin plus ruler band).</summary>
    public static readonly DependencyProperty ContentOffsetXProperty = DependencyProperty.Register(
        nameof(ContentOffsetX), typeof(double), typeof(WorkflowInfoOverlay),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The vertical content offset (canvas layout origin plus ruler band).</summary>
    public static readonly DependencyProperty ContentOffsetYProperty = DependencyProperty.Register(
        nameof(ContentOffsetY), typeof(double), typeof(WorkflowInfoOverlay),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The current visual zoom (1 / Scale).</summary>
    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(double), typeof(WorkflowInfoOverlay),
        new PropertyMetadata(1d) { AffectsRender = true });

    private ITreeComponent? _tree;
    private INotifyPropertyChanged? _layout;
    private readonly System.Windows.Forms.Timer _copyResetTimer = new() { Interval = 1500 };

    // 每行只在自己的输入变化时重建：滚动偏移每帧变时只有第 2、3 行需要重写。
    private readonly char[][] _lineBuffers = CreateLineBuffers();
    private readonly int[] _lineLengths = new int[LineCount];
#if !NET8_0_OR_GREATER
    // 只有 net8+ 的 System.Drawing 才有接收 ReadOnlySpan<char> 的 DrawString；旧 TFM 在成行时物化字符串。
    private readonly string?[] _lineText = new string?[LineCount];
#endif
    private bool _linesValid;
    private bool _countsDirty = true;
    private int _visibleNodes;
    private int _visibleLinks;
    private int _nodeCount;
    private int _linkCount;

    // 各行自己那份输入快照；行与行之间不共享，避免“某行先更新快照影响另一行判断”。
    private double _line0Width, _line0Height;
    private double _line1ScrollX, _line1ScrollY, _line1Width, _line1Height;
    private double _line2ScrollX, _line2ScrollY, _line2OriginX, _line2OriginY, _line2Zoom, _line2Width, _line2Height;
    private double _line3Zoom;
    private double _line4OriginX, _line4OriginY;

    private VisualElement? viewportHost;
    private bool viewportResolved;

    /// <summary>Creates the HUD, its built-in copy button and the model subscriptions.</summary>
    public WorkflowInfoOverlay()
    {
        Width = 276d;
        Height = 138d;
        IsHitTestVisible = false;

        CopyButton = new VisualButton
        {
            Text = "复制",
            Width = 58d,
            Height = 22d,
            FontSize = 11f,
            Foreground = Color.FromArgb(0x7E, 0xC8, 0xFF),
            Background = Color.FromArgb(0x1E, 0x3A, 0x5F),
            BorderBrush = Color.FromArgb(0x7E, 0xC8, 0xFF),
            BorderThickness = new Easel.Controls.Thickness(1f),
            Padding = new Easel.Controls.Thickness(2f),
            CornerRadius = 4f,
        };
        CopyButton.Click += OnCopyClicked;
        _copyResetTimer.Tick += OnCopyResetTimerTick;
        Add(CopyButton);
        SubscribeTree();
    }

    /// <summary>The interactive copy button; the host can restyle it.</summary>
    public VisualButton CopyButton { get; }

    /// <summary>Raised with a short status message after a copy attempt.</summary>
    public event EventHandler<string>? CopyFeedback;

    /// <summary>The horizontal scroll offset.</summary>
    public double ScrollOffsetX
    {
        get => (double)GetValue(ScrollOffsetXProperty)!;
        set => SetValue(ScrollOffsetXProperty, value);
    }

    /// <summary>The vertical scroll offset.</summary>
    public double ScrollOffsetY
    {
        get => (double)GetValue(ScrollOffsetYProperty)!;
        set => SetValue(ScrollOffsetYProperty, value);
    }

    /// <summary>The horizontal content offset.</summary>
    public double ContentOffsetX
    {
        get => (double)GetValue(ContentOffsetXProperty)!;
        set => SetValue(ContentOffsetXProperty, value);
    }

    /// <summary>The vertical content offset.</summary>
    public double ContentOffsetY
    {
        get => (double)GetValue(ContentOffsetYProperty)!;
        set => SetValue(ContentOffsetYProperty, value);
    }

    /// <summary>The current visual zoom (1 / Scale).</summary>
    public double Zoom
    {
        get => (double)GetValue(ZoomProperty)!;
        set => SetValue(ZoomProperty, value);
    }

    /// <summary>The lines the HUD is currently showing, in display order; a host can copy them as text.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            if (_tree is null)
            {
                return [NoTreeLine];
            }

            EnsureLines(FindViewport());
            var lines = new string[LineCount];
            for (var index = 0; index < LineCount; index++)
            {
                lines[index] = GetLineText(index);
            }

            return lines;
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (ReferenceEquals(e.Property, DataContextProperty))
        {
            SubscribeTree();
        }
    }

    private void SubscribeTree()
    {
        UnsubscribeTree();
        _tree = DataContext as ITreeComponent;
        if (_tree is null)
        {
            return;
        }

        if (_tree.Layout is INotifyPropertyChanged layout)
        {
            _layout = layout;
            layout.PropertyChanged += OnModelChanged;
        }

        _tree.Nodes.CollectionChanged += OnCollectionChanged;
        _tree.Links.CollectionChanged += OnCollectionChanged;
        _tree.GetHelper().VisibleItems.CollectionChanged += OnCollectionChanged;
        InvalidateLines();
        InvalidateVisual();
    }

    private void UnsubscribeTree()
    {
        if (_layout is not null)
        {
            _layout.PropertyChanged -= OnModelChanged;
            _layout = null;
        }

        if (_tree is not null)
        {
            _tree.Nodes.CollectionChanged -= OnCollectionChanged;
            _tree.Links.CollectionChanged -= OnCollectionChanged;
            _tree.GetHelper().VisibleItems.CollectionChanged -= OnCollectionChanged;
            _tree = null;
        }

        InvalidateLines();
    }

    private void InvalidateLines()
    {
        _linesValid = false;
        _countsDirty = true;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e) => RequestInvalidate();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 只让元素计数那一行作废并重扫一次 VisibleItems。
        _countsDirty = true;
        RequestInvalidate();
    }

    private void RequestInvalidate()
    {
        // 模型的属性/集合通知可能来自后台线程；InvalidateVisual 必须回到 UI 线程。
        var surface = Surface;
        if (surface is { IsHandleCreated: true, IsDisposed: false } && surface.InvokeRequired)
        {
            try
            {
                surface.BeginInvoke(new Action(InvalidateVisual));
                return;
            }
            catch (InvalidOperationException)
            {
            }
        }

        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override System.Drawing.Size MeasureOverride(System.Drawing.Size availableSize)
    {
        // 版面变化可能换掉具名视口部件，下一帧重新解析；行文本按视口尺寸自行失效。
        viewportResolved = false;
        var width = double.IsNaN(Width) ? availableSize.Width : (int)Math.Round(Width);
        var height = double.IsNaN(Height) ? availableSize.Height : (int)Math.Round(Height);
        CopyButton.Measure(new System.Drawing.Size((int)Math.Round(CopyButton.Width), (int)Math.Round(CopyButton.Height)));
        return new System.Drawing.Size(width, height);
    }

    /// <inheritdoc />
    protected override void ArrangeOverride(System.Drawing.Size finalSize)
    {
        var width = (float)Math.Round(CopyButton.Width);
        var height = (float)Math.Round(CopyButton.Height);
        CopyButton.Arrange(new System.Drawing.RectangleF(finalSize.Width - width - 8f, finalSize.Height - height - 8f, width, height));
    }

    private void OnCopyClicked(object? sender, EventArgs e)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, Lines));
            CopyButton.Text = "已复制";
            CopyFeedback?.Invoke(this, "已复制画布信息");
        }
        catch (ExternalException)
        {
            CopyButton.Text = "复制失败";
            CopyFeedback?.Invoke(this, "复制失败：剪贴板被占用");
        }
        catch (ThreadStateException)
        {
            CopyButton.Text = "复制失败";
            CopyFeedback?.Invoke(this, "复制失败：剪贴板不可用");
        }

        _copyResetTimer.Stop();
        _copyResetTimer.Start();
    }

    private void OnCopyResetTimerTick(object? sender, EventArgs e)
    {
        _copyResetTimer.Stop();
        CopyButton.Text = "复制";
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _copyResetTimer.Stop();
            _copyResetTimer.Dispose();
            UnsubscribeTree();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    protected override void OnRender(Graphics graphics)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0f || height <= 0f)
        {
            return;
        }

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillRectangle(InfoBackground, 0f, 0f, width, height);
        graphics.DrawRectangle(InfoBorder, 0f, 0f, Math.Max(0f, width - 1f), Math.Max(0f, height - 1f));
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var y = 8f;
        var lineBounds = new RectangleF(10f, y, Math.Max(1f, width - 20f - 66f), 20f);
        if (_tree is null)
        {
            DrawNoTreeLine(graphics, lineBounds);
            return;
        }

        EnsureLines(FindViewport());
        for (var index = 0; index < LineCount; index++)
        {
            lineBounds.Y = y;
            DrawLine(graphics, index, lineBounds);
            y += 20f;
        }
    }

    private void EnsureLines(SizeF viewport)
    {
        var layout = _tree!.Layout;
        var actual = layout.ActualSize;
        var scrollX = ScrollOffsetX;
        var scrollY = ScrollOffsetY;
        var originX = ContentOffsetX;
        var originY = ContentOffsetY;
        var zoom = Zoom <= 0d ? 1d : Zoom;

        if (!_linesValid)
        {
            _countsDirty = !CountVisible();
            _linesValid = true;

            RebuildLine0(actual.Width, actual.Height);
            _line0Width = actual.Width;
            _line0Height = actual.Height;

            RebuildLine1(scrollX, scrollY, viewport);
            _line1ScrollX = scrollX;
            _line1ScrollY = scrollY;
            _line1Width = viewport.Width;
            _line1Height = viewport.Height;

            RebuildLine2(scrollX, scrollY, originX, originY, zoom, viewport);
            _line2ScrollX = scrollX;
            _line2ScrollY = scrollY;
            _line2OriginX = originX;
            _line2OriginY = originY;
            _line2Zoom = zoom;
            _line2Width = viewport.Width;
            _line2Height = viewport.Height;

            RebuildLine3(zoom);
            _line3Zoom = zoom;

            RebuildLine4(originX, originY);
            _line4OriginX = originX;
            _line4OriginY = originY;

            RebuildLine5();
            return;
        }

        if (actual.Width != _line0Width || actual.Height != _line0Height)
        {
            RebuildLine0(actual.Width, actual.Height);
            _line0Width = actual.Width;
            _line0Height = actual.Height;
        }

        if (scrollX != _line1ScrollX || scrollY != _line1ScrollY
            || viewport.Width != _line1Width || viewport.Height != _line1Height)
        {
            RebuildLine1(scrollX, scrollY, viewport);
            _line1ScrollX = scrollX;
            _line1ScrollY = scrollY;
            _line1Width = viewport.Width;
            _line1Height = viewport.Height;
        }

        if (scrollX != _line2ScrollX || scrollY != _line2ScrollY
            || originX != _line2OriginX || originY != _line2OriginY || zoom != _line2Zoom
            || viewport.Width != _line2Width || viewport.Height != _line2Height)
        {
            RebuildLine2(scrollX, scrollY, originX, originY, zoom, viewport);
            _line2ScrollX = scrollX;
            _line2ScrollY = scrollY;
            _line2OriginX = originX;
            _line2OriginY = originY;
            _line2Zoom = zoom;
            _line2Width = viewport.Width;
            _line2Height = viewport.Height;
        }

        if (zoom != _line3Zoom)
        {
            RebuildLine3(zoom);
            _line3Zoom = zoom;
        }

        if (originX != _line4OriginX || originY != _line4OriginY)
        {
            RebuildLine4(originX, originY);
            _line4OriginX = originX;
            _line4OriginY = originY;
        }

        if (_countsDirty)
        {
            _countsDirty = !CountVisible();
            RebuildLine5();
        }
    }

    private bool CountVisible()
    {
        // 虚拟化在别的线程增删 VisibleItems：先快照再枚举，节点/连线总数与可见集取自同一时刻。
        IWorkflowComponent[] items;
        try
        {
            items = _tree!.GetHelper().VisibleItems.ToArray();
        }
        catch (InvalidOperationException)
        {
            // 快照途中集合又变了：保留上一次的计数，下一帧再扫。
            return false;
        }

        var nodeCount = _tree!.Nodes.Count;
        var linkCount = _tree.Links.Count;
        var visibleNodes = 0;
        var visibleLinks = 0;
        foreach (var item in items)
        {
            // VisibleItems is virtualized and may briefly retain a removed node or link.
            // Only count items that still belong to the tree; the totals come from the same snapshot.
            if (item is INodeComponent node)
            {
                if (_tree.Nodes.Contains(node)) visibleNodes++;
            }
            else if (item is ILinkComponent link
                     && !ReferenceEquals(link, _tree.VirtualLink)
                     && _tree.Links.Contains(link))
            {
                visibleLinks++;
            }
        }

        _visibleNodes = visibleNodes;
        _visibleLinks = visibleLinks;
        _nodeCount = nodeCount;
        _linkCount = linkCount;
        return true;
    }

    private static char[][] CreateLineBuffers()
    {
        var buffers = new char[LineCount][];
        for (var index = 0; index < LineCount; index++)
        {
            buffers[index] = new char[LineCapacity];
        }

        return buffers;
    }

    private void RebuildLine0(double width, double height)
    {
        var buffer = _lineBuffers[0];
        var position = 0;
        AppendLiteral(buffer, ref position, "画布 ");
        AppendNumber(buffer, ref position, width);
        AppendLiteral(buffer, ref position, " × ");
        AppendNumber(buffer, ref position, height);
        FinishLine(0, position);
    }

    private void RebuildLine1(double scrollX, double scrollY, SizeF viewport)
    {
        var buffer = _lineBuffers[1];
        var position = 0;
        AppendLiteral(buffer, ref position, "视口(画布) ");
        AppendNumber(buffer, ref position, scrollX);
        AppendLiteral(buffer, ref position, ", ");
        AppendNumber(buffer, ref position, scrollY);
        AppendLiteral(buffer, ref position, "  ");
        AppendNumber(buffer, ref position, viewport.Width);
        AppendLiteral(buffer, ref position, "×");
        AppendNumber(buffer, ref position, viewport.Height);
        FinishLine(1, position);
    }

    private void RebuildLine2(double scrollX, double scrollY, double originX, double originY, double zoom, SizeF viewport)
    {
        var buffer = _lineBuffers[2];
        var position = 0;
        AppendLiteral(buffer, ref position, "视口(世界) ");
        AppendNumber(buffer, ref position, scrollX - originX);
        AppendLiteral(buffer, ref position, ", ");
        AppendNumber(buffer, ref position, scrollY - originY);
        AppendLiteral(buffer, ref position, "  ");
        AppendNumber(buffer, ref position, viewport.Width / zoom);
        AppendLiteral(buffer, ref position, "×");
        AppendNumber(buffer, ref position, viewport.Height / zoom);
        FinishLine(2, position);
    }

    private void RebuildLine3(double zoom)
    {
        var buffer = _lineBuffers[3];
        var position = 0;
        AppendLiteral(buffer, ref position, "缩放 ");
        AppendDouble(buffer, ref position, Math.Round(zoom * 100d), null);
        AppendLiteral(buffer, ref position, "%  ·  相机 ");
        AppendDouble(buffer, ref position, zoom, "0.00");
        FinishLine(3, position);
    }

    private void RebuildLine4(double originX, double originY)
    {
        var buffer = _lineBuffers[4];
        var position = 0;
        AppendLiteral(buffer, ref position, "原点 ");
        AppendNumber(buffer, ref position, originX);
        AppendLiteral(buffer, ref position, ", ");
        AppendNumber(buffer, ref position, originY);
        FinishLine(4, position);
    }

    private void RebuildLine5()
    {
        var buffer = _lineBuffers[5];
        var position = 0;
        AppendLiteral(buffer, ref position, "元素 节点 ");
        AppendInteger(buffer, ref position, _visibleNodes);
        AppendLiteral(buffer, ref position, "/");
        AppendInteger(buffer, ref position, _nodeCount);
        AppendLiteral(buffer, ref position, " · 连线 ");
        AppendInteger(buffer, ref position, _visibleLinks);
        AppendLiteral(buffer, ref position, "/");
        AppendInteger(buffer, ref position, _linkCount);
        FinishLine(5, position);
    }

    private void FinishLine(int index, int length)
    {
        _lineLengths[index] = length;
#if !NET8_0_OR_GREATER
        _lineText[index] = new string(_lineBuffers[index], 0, length);
#endif
    }

    private static void AppendLiteral(char[] buffer, ref int position, string literal)
    {
        literal.CopyTo(0, buffer, position, literal.Length);
        position += literal.Length;
    }

    // 与原 Format 相同的单位：<1e4 取整，<1e6 以 K 计 1 位小数，再往上以 M 计。
    private static void AppendNumber(char[] buffer, ref int position, double value)
    {
        var abs = Math.Abs(value);
        if (abs < 10000d)
        {
            AppendDouble(buffer, ref position, Math.Round(value), null);
            return;
        }

        if (abs < 1000000d)
        {
            AppendDouble(buffer, ref position, Math.Round(value / 1000d, 1), null);
            buffer[position++] = 'K';
            return;
        }

        AppendDouble(buffer, ref position, Math.Round(value / 1000000d, 1), null);
        buffer[position++] = 'M';
    }

    private static void AppendDouble(char[] buffer, ref int position, double value, string? format)
    {
#if NETFRAMEWORK
        var text = format is null ? value.ToString(CultureInfo.CurrentCulture) : value.ToString(format, CultureInfo.CurrentCulture);
        text.CopyTo(0, buffer, position, text.Length);
        position += text.Length;
#else
        if (!value.TryFormat(buffer.AsSpan(position), out var written, format, CultureInfo.CurrentCulture))
        {
            // 仅当缓冲区不足（理论上不可能）时退回字符串，保证显示值完整。
            var text = format is null ? value.ToString(CultureInfo.CurrentCulture) : value.ToString(format, CultureInfo.CurrentCulture);
            text.CopyTo(0, buffer, position, text.Length);
            written = text.Length;
        }

        position += written;
#endif
    }

    private static void AppendInteger(char[] buffer, ref int position, int value)
    {
#if NETFRAMEWORK
        var text = value.ToString(CultureInfo.CurrentCulture);
        text.CopyTo(0, buffer, position, text.Length);
        position += text.Length;
#else
        if (!value.TryFormat(buffer.AsSpan(position), out var written, default, CultureInfo.CurrentCulture))
        {
            var text = value.ToString(CultureInfo.CurrentCulture);
            text.CopyTo(0, buffer, position, text.Length);
            written = text.Length;
        }

        position += written;
#endif
    }

    private string GetLineText(int index)
    {
#if NET8_0_OR_GREATER
        return new string(_lineBuffers[index], 0, _lineLengths[index]);
#else
        return _lineText[index] ?? string.Empty;
#endif
    }

    private void DrawLine(Graphics graphics, int index, RectangleF bounds)
    {
#if NET8_0_OR_GREATER
        graphics.DrawString(_lineBuffers[index].AsSpan(0, _lineLengths[index]), InfoFont, InfoText, bounds, InfoFormat);
#else
        graphics.DrawString(GetLineText(index), InfoFont, InfoText, bounds, InfoFormat);
#endif
    }

    private static void DrawNoTreeLine(Graphics graphics, RectangleF bounds)
    {
#if NET8_0_OR_GREATER
        graphics.DrawString(NoTreeLine.AsSpan(), InfoFont, InfoText, bounds, InfoFormat);
#else
        graphics.DrawString(NoTreeLine, InfoFont, InfoText, bounds, InfoFormat);
#endif
    }

    private SizeF FindViewport()
    {
        if (!viewportResolved)
        {
            // 具名视口部件只在版面变化时重新查找；每帧重画不该为此再扫一遍整棵树。
            viewportResolved = true;
            viewportHost = null;

            VisualElement root = this;
            while (root.ParentElement is { } parent)
            {
                root = parent;
            }

            viewportHost = FindNamed(root, "PART_SurfaceBorder");
        }

        return viewportHost is { } border
            ? new SizeF(border.Bounds.Width, border.Bounds.Height)
            : Bounds.Size;
    }

    private static VisualElement? FindNamed(VisualElement root, string name)
    {
        if (string.Equals(root.Name, name, StringComparison.Ordinal))
        {
            return root;
        }

        foreach (var child in root.Children)
        {
            if (child is VisualElement element && FindNamed(element, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}

// VeloxDev customization: customize the curve, colours, thickness and hit-test policy here.
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using Easel;
using VeloxDev.WorkflowSystem;
using DrawingPen = System.Drawing.Pen;

namespace Demo.Views.Workflow;

/// <summary>Cubic Bézier connection that publishes the curve Core hit-tests and paints it in canvas-local coordinates.</summary>
public sealed partial class LinkView : Easel.Visuals.Controls.UserControl
{
    private const double MinimumPull = 40d;
    private ILinkComponent? _publishedLink;
    private RectangleF _lastInvalidationBounds;

    // Reuse the draw objects and the curve: a pan only scrolls the viewport, so unchanged endpoints allocate nothing per frame.
    private readonly GraphicsPath _path = new();
    private readonly DrawingPen _pen = new(Color.White);
    private static readonly float[] VirtualDashPattern = [4f, 2f];
    private double _p0x, _p0y, _p1x, _p1y, _p2x, _p2y, _p3x, _p3y;
    private double _boundsLeft, _boundsTop, _boundsRight, _boundsBottom;
    private LinkCurve? _curve;
    private LinkCurve? _publishedCurve;
    private ILinkComponent? _cachedLink;
    private double _cachedStartLeft, _cachedStartTop, _cachedEndLeft, _cachedEndTop;
    private bool _cachedVirtual;
    private bool _geometryCached;

    #region Dependency properties

    /// <summary>The sender port's world X.</summary>
    public static readonly DependencyProperty StartLeftProperty = DependencyProperty.Register(
        nameof(StartLeft), typeof(double), typeof(LinkView),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The sender port's world Y.</summary>
    public static readonly DependencyProperty StartTopProperty = DependencyProperty.Register(
        nameof(StartTop), typeof(double), typeof(LinkView),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The receiver port's world X.</summary>
    public static readonly DependencyProperty EndLeftProperty = DependencyProperty.Register(
        nameof(EndLeft), typeof(double), typeof(LinkView),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>The receiver port's world Y.</summary>
    public static readonly DependencyProperty EndTopProperty = DependencyProperty.Register(
        nameof(EndTop), typeof(double), typeof(LinkView),
        new PropertyMetadata(0d) { AffectsRender = true });

    /// <summary>Whether the owning link is currently visible.</summary>
    public static readonly DependencyProperty CanRenderProperty = DependencyProperty.Register(
        nameof(CanRender), typeof(bool), typeof(LinkView),
        new PropertyMetadata(true) { AffectsRender = true });

    /// <summary>Whether the curve is drawn dashed as a virtual (unattached) link.</summary>
    public static readonly DependencyProperty IsVirtualProperty = DependencyProperty.Register(
        nameof(IsVirtual), typeof(bool), typeof(LinkView),
        new PropertyMetadata(false) { AffectsRender = true });

    /// <summary>The resting line colour.</summary>
    public static readonly DependencyProperty LineColorProperty = DependencyProperty.Register(
        nameof(LineColor), typeof(Color), typeof(LinkView),
        new PropertyMetadata(ParseColor("#DDFFFFFF")) { AffectsRender = true });

    /// <summary>The resting line width.</summary>
    public static readonly DependencyProperty LineThicknessProperty = DependencyProperty.Register(
        nameof(LineThickness), typeof(float), typeof(LinkView),
        new PropertyMetadata(ParseThickness("2")) { AffectsRender = true });

    /// <summary>The line colour used while the link is highlighted.</summary>
    public static readonly DependencyProperty HighlightColorProperty = DependencyProperty.Register(
        nameof(HighlightColor), typeof(Color), typeof(LinkView),
        new PropertyMetadata(Color.White) { AffectsRender = true });

    /// <summary>The line width used while the link is highlighted.</summary>
    public static readonly DependencyProperty HighlightThicknessProperty = DependencyProperty.Register(
        nameof(HighlightThickness), typeof(float), typeof(LinkView),
        new PropertyMetadata(ParseThickness("2") * 1.75f) { AffectsRender = true });

    /// <summary>Whether the link is highlighted.</summary>
    public static readonly DependencyProperty IsHighlightedProperty = DependencyProperty.Register(
        nameof(IsHighlighted), typeof(bool), typeof(LinkView),
        new PropertyMetadata(false) { AffectsRender = true });

    /// <summary>Creates the view and keeps it out of the hit-test path.</summary>
    public LinkView()
    {
        InitializeComponent();
        IsHitTestVisible = false;
        // Easel culls a visual by its Bounds; this view spans the canvas but draws into negative
        // canvas-local coordinates outside that box. UnboundedHitTest opts it out of the damage cull
        // (hit-testing stays off), so links render in every quadrant.
        UnboundedHitTest = true;
    }

    /// <summary>The sender port's world X.</summary>
    public double StartLeft { get => (double)GetValue(StartLeftProperty)!; set => SetValue(StartLeftProperty, value); }

    /// <summary>The sender port's world Y.</summary>
    public double StartTop { get => (double)GetValue(StartTopProperty)!; set => SetValue(StartTopProperty, value); }

    /// <summary>The receiver port's world X.</summary>
    public double EndLeft { get => (double)GetValue(EndLeftProperty)!; set => SetValue(EndLeftProperty, value); }

    /// <summary>The receiver port's world Y.</summary>
    public double EndTop { get => (double)GetValue(EndTopProperty)!; set => SetValue(EndTopProperty, value); }

    /// <summary>Whether the owning link is currently visible.</summary>
    public bool CanRender { get => (bool)GetValue(CanRenderProperty)!; set => SetValue(CanRenderProperty, value); }

    /// <summary>Whether the curve is drawn dashed as a virtual (unattached) link.</summary>
    public bool IsVirtual { get => (bool)GetValue(IsVirtualProperty)!; set => SetValue(IsVirtualProperty, value); }

    /// <summary>The resting line colour.</summary>
    public Color LineColor { get => (Color)GetValue(LineColorProperty)!; set => SetValue(LineColorProperty, value); }

    /// <summary>The resting line width.</summary>
    public float LineThickness { get => (float)GetValue(LineThicknessProperty)!; set => SetValue(LineThicknessProperty, value); }

    /// <summary>The line colour used while the link is highlighted.</summary>
    public Color HighlightColor { get => (Color)GetValue(HighlightColorProperty)!; set => SetValue(HighlightColorProperty, value); }

    /// <summary>The line width used while the link is highlighted.</summary>
    public float HighlightThickness { get => (float)GetValue(HighlightThicknessProperty)!; set => SetValue(HighlightThicknessProperty, value); }

    /// <summary>Whether the link is highlighted.</summary>
    public bool IsHighlighted { get => (bool)GetValue(IsHighlightedProperty)!; set => SetValue(IsHighlightedProperty, value); }

    #endregion

    #region Render

    /// <inheritdoc />
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (ReferenceEquals(e.Property, DataContextProperty))
        {
            _publishedLink?.PublishCurve(null);
            _publishedLink = null;
            _publishedCurve = null;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override RectangleF GetInvalidationBounds()
    {
        // The view spans the whole canvas while the curve can reach negative canvas-local coordinates: invalidating only
        // 0..Bounds leaves those quadrants stale until a full repaint.
        if (CanRender && DataContext is ILinkComponent link && link.IsRenderReady()
            && double.IsFinite(StartLeft) && double.IsFinite(StartTop)
            && double.IsFinite(EndLeft) && double.IsFinite(EndTop))
        {
            EnsureGeometry(link, out var isVirtual);
            var bounds = RectangleF.FromLTRB(
                (float)_boundsLeft, (float)_boundsTop, (float)_boundsRight, (float)_boundsBottom);
            bounds.Inflate(12f, 12f);

            // The rubber band moves every pointer frame and can run into negative canvas-local coordinates:
            // cover the whole view AND the curve's own box. The view box alone is 0..Width (positive
            // only), which is what clipped the rubber band to the positive quadrant.
            if (isVirtual || (link.Sender?.Parent is null && link.Receiver?.Parent is null))
            {
                return RectangleF.Union(new RectangleF(0f, 0f, Bounds.Width, Bounds.Height), bounds);
            }

            // A partial repaint clipped to the NEW curve leaves the previous segment stale (and can
            // clip the new one at the old damage edge); cover both the old and the new curve.
            if (_lastInvalidationBounds.Width > 0f && _lastInvalidationBounds.Height > 0f)
            {
                bounds = RectangleF.Union(bounds, _lastInvalidationBounds);
            }

            return bounds;
        }

        // Hiding / unbinding (the rubber band is reset on a blank release) must erase the LAST drawn
        // curve: the current geometry is already gone, and the base box (0..Width) misses every
        // negative-world segment, so the old dashes would stay on screen until something repaints.
        var fallback = base.GetInvalidationBounds();
        if (_lastInvalidationBounds.Width > 0f && _lastInvalidationBounds.Height > 0f)
        {
            return RectangleF.Union(fallback, _lastInvalidationBounds);
        }

        return fallback;
    }

    /// <inheritdoc />
    protected override void OnRender(Graphics graphics)
    {
        if (!CanRender || DataContext is not ILinkComponent link || !link.IsRenderReady())
        {
            RetractPublishedCurve();
            return;
        }

        EnsureGeometry(link, out var isVirtual);
        _lastInvalidationBounds = RectangleF.FromLTRB(
            (float)_boundsLeft, (float)_boundsTop, (float)_boundsRight, (float)_boundsBottom);
        _lastInvalidationBounds.Inflate(12f, 12f);

        if (!ReferenceEquals(_publishedLink, link))
        {
            _publishedLink?.PublishCurve(null);
            _publishedLink = link;
            _publishedCurve = null;
        }

        // The curve is replaced only on a geometry change; GetInvalidationBounds may build it first,
        // so publish on object identity rather than a separate dirty flag.
        if (!ReferenceEquals(_publishedCurve, _curve))
        {
            link.PublishCurve(_curve, this);
            _publishedCurve = _curve;
        }

        _pen.Color = IsHighlighted ? HighlightColor : LineColor;
        _pen.Width = IsHighlighted ? HighlightThickness : LineThickness;
        _pen.StartCap = LineCap.Round;
        _pen.EndCap = LineCap.Round;
        if (isVirtual)
        {
            _pen.DashStyle = DashStyle.Custom;
            _pen.DashPattern = VirtualDashPattern;
        }
        else
        {
            _pen.DashStyle = DashStyle.Solid;
        }

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.DrawPath(_pen, _path);
    }

    // 未就绪/不可见时不画，也要收回已发布的曲线，否则旧曲线仍能被命中。
    private void RetractPublishedCurve()
    {
        _publishedLink?.PublishCurve(null);
        _publishedLink = null;
        _publishedCurve = null;
    }

    // Recompute the control points, curve and path only when an endpoint or the virtual flag changes.
    private bool EnsureGeometry(ILinkComponent link, out bool isVirtual)
    {
        isVirtual = IsVirtual || (link.Sender?.Parent is null && link.Receiver?.Parent is null);
        if (_geometryCached
            && ReferenceEquals(_cachedLink, link)
            && _cachedVirtual == isVirtual
            && _cachedStartLeft == StartLeft && _cachedStartTop == StartTop
            && _cachedEndLeft == EndLeft && _cachedEndTop == EndTop)
        {
            return false;
        }

        var points = LinkCurve.LinkCurvePoints(link, StartLeft, StartTop, EndLeft, EndTop, MinimumPull);
        _p0x = points[0].X;
        _p0y = points[0].Y;
        _p1x = points[1].X;
        _p1y = points[1].Y;
        _p2x = points[2].X;
        _p2y = points[2].Y;
        _p3x = points[3].X;
        _p3y = points[3].Y;
        _boundsLeft = Math.Min(Math.Min(_p0x, _p1x), Math.Min(_p2x, _p3x));
        _boundsTop = Math.Min(Math.Min(_p0y, _p1y), Math.Min(_p2y, _p3y));
        _boundsRight = Math.Max(Math.Max(_p0x, _p1x), Math.Max(_p2x, _p3x));
        _boundsBottom = Math.Max(Math.Max(_p0y, _p1y), Math.Max(_p2y, _p3y));

        _path.Reset();
        _path.AddBezier(
            (float)_p0x, (float)_p0y,
            (float)_p1x, (float)_p1y,
            (float)_p2x, (float)_p2y,
            (float)_p3x, (float)_p3y);

        _curve = LinkCurve.FromCubic(
            _p0x, _p0y, _p1x, _p1y,
            _p2x, _p2y, _p3x, _p3y);

        _cachedLink = link;
        _cachedStartLeft = StartLeft;
        _cachedStartTop = StartTop;
        _cachedEndLeft = EndLeft;
        _cachedEndTop = EndTop;
        _cachedVirtual = isVirtual;
        _geometryCached = true;
        return true;
    }

    #endregion

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _publishedLink?.PublishCurve(null);
            _publishedLink = null;
            _publishedCurve = null;
            _path.Dispose();
            _pen.Dispose();
        }

        base.Dispose(disposing);
    }

    private static Color ParseColor(string token) => XamlRuntime.ParseColor(token);

    private static float ParseThickness(string token)
        => float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 2f;
}

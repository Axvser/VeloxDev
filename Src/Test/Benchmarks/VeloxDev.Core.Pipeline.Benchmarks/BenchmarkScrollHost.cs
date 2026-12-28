using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Minimal scroll host for the isolated SurfaceScrollerCore scenario.</summary>
internal sealed class BenchmarkScrollHost : ISurfaceScrollHost
{
    private readonly CanvasLayout _layout = new()
    {
        OriginSize = new Size(8000d, 6000d),
    };

    internal BenchmarkScrollHost()
    {
        WheelProfile = SurfaceWheelProfile.FromLines(
            SurfaceScrollerCore.DefaultWheelDelta,
            3d,
            SurfaceScrollerCore.DefaultLineHeight);
    }

    public CanvasLayout? Layout => _layout;

    public double ViewportWidth => 1200d;

    public double ViewportHeight => 800d;

    public double HorizontalOffset { get; private set; }

    public double VerticalOffset { get; private set; }

    public double HorizontalMaximum => 1_000_000d;

    public double VerticalMaximum => 1_000_000d;

    public SurfaceWheelProfile WheelProfile { get; }

    public void Reset()
    {
        HorizontalOffset = 1000d;
        VerticalOffset = 1000d;
    }

    public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
    {
        if (horizontalOffset is { } x) HorizontalOffset = x;
        if (verticalOffset is { } y) VerticalOffset = y;
    }

    public void ExpandCanvas()
    {
    }
}

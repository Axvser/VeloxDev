using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Test.WorkflowSystem;

internal sealed class FakeScrollHost : ISurfaceScrollHost
{
    public FakeScrollHost(CanvasLayout layout)
    {
        Layout = layout;
    }

    public CanvasLayout? Layout { get; }
    public double ViewportWidth { get; set; } = 200d;
    public double ViewportHeight { get; set; } = 200d;
    public double HorizontalOffset { get; set; }
    public double VerticalOffset { get; set; }
    public int ExpandCalls { get; private set; }
    public double HorizontalMaximum => Math.Max(0d, Layout!.ActualSize.Width - ViewportWidth);
    public double VerticalMaximum => Math.Max(0d, Layout!.ActualSize.Height - ViewportHeight);
    public SurfaceWheelProfile WheelProfile => SurfaceWheelProfile.FromPixels(120d, 120d);

    public void ApplyOffset(double? horizontalOffset, double? verticalOffset)
    {
        if (horizontalOffset is { } x) HorizontalOffset = x;
        if (verticalOffset is { } y) VerticalOffset = y;
    }

    public void ExpandCanvas() => ExpandCalls++;
}

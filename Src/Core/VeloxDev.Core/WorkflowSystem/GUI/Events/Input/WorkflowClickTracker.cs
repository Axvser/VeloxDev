using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Synthesizes a click count for pointer event sources that do not report one. A second press with the
/// same button near the previous position within <see cref="IntervalMs"/> counts as a double click.
/// </summary>
public sealed class WorkflowClickTracker
{
    /// <summary>Maximum time between two presses for them to count as one double click, in milliseconds.</summary>
    public const int IntervalMs = 500;

    /// <summary>Maximum pointer drift between the two presses, in canvas-local units.</summary>
    public const double Distance = 4d;

    private long _lastTime;
    private double _lastX;
    private double _lastY;
    private int _lastButton;
    private int _count;

    /// <summary>Records one press and returns its click count (1 for a single click, 2 or more for a repeated one).</summary>
    /// <param name="x">Pointer x in canvas-local units.</param>
    /// <param name="y">Pointer y in canvas-local units.</param>
    /// <param name="button">The pressed button identifier.</param>
    /// <returns>The click count for this press.</returns>
    public int Next(double x, double y, int button)
    {
        var now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        var repeated = _count > 0
                       && button == _lastButton
                       && now - _lastTime <= IntervalMs
                       && Math.Abs(x - _lastX) <= Distance
                       && Math.Abs(y - _lastY) <= Distance;
        _count = repeated ? _count + 1 : 1;
        _lastTime = now;
        _lastX = x;
        _lastY = y;
        _lastButton = button;
        return _count;
    }

    /// <summary>Forgets the previous press.</summary>
    public void Reset()
    {
        _count = 0;
        _lastTime = 0;
    }
}

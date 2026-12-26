namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// One browser pointer packet sent by <c>initSurface</c> and <c>initMinimap</c> into the C# input route.
/// It carries canvas-local coordinates, the browser button and modifier bits, the DOM hit target id, the
/// source layer, the surface epoch/frame and a viewport snapshot, so a routed move needs no extra
/// <c>toCanvasLocal</c> interop call.
/// </summary>
public sealed class PointerInputPacket
{
    /// <summary>What the pointer did.</summary>
    public SurfacePointerKind Kind { get; init; }

    /// <summary>Pointer x in the canvas-local (or overlay-local for a minimap) space.</summary>
    public double LocalX { get; init; }

    /// <summary>Pointer y in the canvas-local (or overlay-local for a minimap) space.</summary>
    public double LocalY { get; init; }

    /// <summary>Pointer x in viewport coordinates.</summary>
    public double ClientX { get; init; }

    /// <summary>Pointer y in viewport coordinates.</summary>
    public double ClientY { get; init; }

    /// <summary>The browser's <c>MouseEvent.button</c> for a press/release; -1 when not applicable.</summary>
    public int Button { get; init; }

    /// <summary>Click count reported by the browser.</summary>
    public int ClickCount { get; init; } = 1;

    /// <summary>Core modifier bitmask (Alt=1, Control=2, Shift=4, Meta=8).</summary>
    public int Modifiers { get; init; }

    /// <summary>The <c>data-veloxdev-node-id</c> or <c>data-veloxdev-slot-id</c> under the pointer, when any.</summary>
    public string? TargetId { get; init; }

    /// <summary>The layer stamped on the hit element (<c>data-veloxdev-layer</c>); zero when unknown.</summary>
    public int Layer { get; init; }

    /// <summary>The surface epoch that produced the packet; stale epochs are ignored.</summary>
    public int Epoch { get; init; }

    /// <summary>The last surface frame id visible to JavaScript when the packet was built.</summary>
    public long FrameId { get; init; }

    /// <summary>The scroll container's horizontal scroll offset when the packet was built.</summary>
    public double ScrollX { get; init; }

    /// <summary>The scroll container's vertical scroll offset when the packet was built.</summary>
    public double ScrollY { get; init; }

    /// <summary>The visible viewport width when the packet was built.</summary>
    public double ViewportWidth { get; init; }

    /// <summary>The visible viewport height when the packet was built.</summary>
    public double ViewportHeight { get; init; }

    /// <summary>
    /// Whether the packet originated inside the minimap overlay. The surface input route skips these;
    /// the minimap overlay owns them through its own Core pipeline.
    /// </summary>
    public bool FromMinimap { get; init; }
}

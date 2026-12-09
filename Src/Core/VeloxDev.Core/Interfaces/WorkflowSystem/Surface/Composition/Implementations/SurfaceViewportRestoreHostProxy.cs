namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Forwards viewport restore to a host that an adapter creates lazily. Until the target exists the
/// proxy keeps the surface inert; once it exists every call goes to the adapter's host.
/// </summary>
public sealed class SurfaceViewportRestoreHostProxy : ISurfaceViewportRestoreHost
{
    /// <summary>The adapter host currently owning restore, or <see langword="null"/> before attach.</summary>
    public ISurfaceViewportRestoreHost? Target { get; set; }

    /// <inheritdoc />
    public bool IsRestoreEnabled => Target?.IsRestoreEnabled ?? false;

    /// <inheritdoc />
    public double HorizontalMaximum => Target?.HorizontalMaximum ?? 0;

    /// <inheritdoc />
    public double VerticalMaximum => Target?.VerticalMaximum ?? 0;

    /// <inheritdoc />
    public void ApplyOffset(double horizontalOffset, double verticalOffset)
        => Target?.ApplyOffset(horizontalOffset, verticalOffset);

    /// <inheritdoc />
    public void DeferRestore(Action restore)
    {
        if (Target is { } target) target.DeferRestore(restore);
    }
}

namespace VeloxDev.WorkflowSystem;


/// <summary>A metrics source backed by an adapter's existing read function.</summary>
public sealed class DelegateSurfaceMetricsSource(Func<SurfaceMetrics> read) : ISurfaceMetricsSource
{
    private readonly Func<SurfaceMetrics> read = read ?? throw new ArgumentNullException(nameof(read));

    /// <inheritdoc />
    public SurfaceMetrics ReadMetrics() => read();
}

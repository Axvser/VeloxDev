namespace VeloxDev.WorkflowSystem;


/// <summary>A metrics source that reports the default surface snapshot.</summary>
public sealed class NullSurfaceMetricsSource : ISurfaceMetricsSource
{
    /// <summary>The shared instance.</summary>
    public static readonly NullSurfaceMetricsSource Instance = new();

    /// <inheritdoc />
    public SurfaceMetrics ReadMetrics() => default;
}

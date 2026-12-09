namespace VeloxDev.WorkflowSystem;


/// <summary>A minimap assembled from its three roles.</summary>
/// <typeparam name="TSurface">The platform drawing surface.</typeparam>
public sealed class WorkflowMinimapComposition<TSurface> : IWorkflowMinimap<TSurface>
{
    /// <summary>Creates a minimap from its renderer, input host and viewport host.</summary>
    public WorkflowMinimapComposition(
        IMinimapRenderer<TSurface> renderer,
        IMinimapInputHost input,
        IMinimapViewportHost viewport)
    {
        Renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        Input = input ?? throw new ArgumentNullException(nameof(input));
        Viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
    }

    /// <inheritdoc />
    public IMinimapRenderer<TSurface> Renderer { get; }

    /// <inheritdoc />
    public IMinimapInputHost Input { get; }

    /// <inheritdoc />
    public IMinimapViewportHost Viewport { get; }
}

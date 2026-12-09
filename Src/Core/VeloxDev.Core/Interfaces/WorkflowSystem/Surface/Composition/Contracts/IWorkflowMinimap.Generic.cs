namespace VeloxDev.WorkflowSystem;


/// <summary>The platform roles a minimap exposes.</summary>
/// <typeparam name="TSurface">The platform drawing surface.</typeparam>
public interface IWorkflowMinimap<TSurface>
{
    /// <summary>Draws one minimap pass.</summary>
    IMinimapRenderer<TSurface> Renderer { get; }

    /// <summary>Receives minimap pointer input.</summary>
    IMinimapInputHost Input { get; }

    /// <summary>Maps viewport state to the minimap and back.</summary>
    IMinimapViewportHost Viewport { get; }
}

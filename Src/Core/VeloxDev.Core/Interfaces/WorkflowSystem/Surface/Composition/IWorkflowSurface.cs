namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The platform roles a workflow surface exposes. The interface is a composition of the four role
/// contracts, so an adapter can expose one object and Core can consume the whole surface without
/// knowing which platform object owns each role.
/// </summary>
public interface IWorkflowSurface :
    IWorkflowSurfaceScroller,
    IWorkflowSurfaceNavigator,
    ISurfaceMetricsSource,
    ISurfaceViewportRestoreHost
{
}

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

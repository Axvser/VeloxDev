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

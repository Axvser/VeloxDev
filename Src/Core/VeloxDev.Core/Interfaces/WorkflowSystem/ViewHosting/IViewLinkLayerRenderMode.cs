namespace VeloxDev.WorkflowSystem;

/// <summary>
/// An optional hint on <see cref="IViewLinkLayer{THost,TItem}"/> that says whether the pool must render links on
/// every visible-set change.
/// </summary>
/// <remarks>
/// A layer that keeps links out of the main pool only to draw them on its own schedule returns
/// <see langword="false"/>; the pool then skips the full visible-set scan and the <c>Render</c> call it would
/// otherwise make for every collection notification. Layers that do not implement this interface keep the
/// existing per-change behavior.
/// </remarks>
public interface IViewLinkLayerRenderMode
{
    /// <summary>
    /// Gets whether the pool should call <see cref="IViewLinkLayer{THost,TItem}.Render"/> whenever the visible set
    /// changes.
    /// </summary>
    bool RendersOnCollectionChange { get; }
}

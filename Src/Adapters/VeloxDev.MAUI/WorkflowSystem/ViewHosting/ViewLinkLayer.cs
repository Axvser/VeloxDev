using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.ViewHosting;

/// <summary>Keeps link items out of the main pool; the shared link overlay draws every visible link itself.</summary>
/// <remarks>
/// <see cref="Render"/> is a no-op: <c>WorkflowLinkOverlay</c> already enumerates
/// <see cref="ITreeHelper.VisibleItems"/> and paints the link items from that set. This
/// layer exists so the pool never materializes a link view.
/// </remarks>
public sealed class ViewLinkLayer : IViewLinkLayer<Layout, IWorkflowComponent>, IViewLinkLayerRenderMode
{
    /// <inheritdoc />
    public bool IsActive => true;

    /// <inheritdoc />
    /// <remarks>
    /// Links are pulled from the visible set by the overlay, so the pool must not scan that set and call
    /// <see cref="Render"/> once per collection notification.
    /// </remarks>
    public bool RendersOnCollectionChange => false;

    /// <inheritdoc />
    public bool Handles(IWorkflowComponent item) => item is ILinkComponent;

    /// <inheritdoc />
    public void Render(Layout host, IReadOnlyList<IWorkflowComponent> items)
    {
        // 连线由 WorkflowLinkOverlay 从 VisibleItems 直接绘制；本层只负责把它们挡在主池之外。
    }
}

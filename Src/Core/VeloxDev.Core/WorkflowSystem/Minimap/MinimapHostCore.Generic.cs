using System.Collections.Specialized;
using System.ComponentModel;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The shared composition of a minimap: it groups the platform renderer, viewport and input layers and
/// supplies the defaults; every platform-specific decision stays in those layers.
/// </summary>
/// <typeparam name="TSurface">The platform drawing surface.</typeparam>
/// <typeparam name="TRenderer">The platform renderer implementation.</typeparam>
/// <typeparam name="TViewport">The platform viewport implementation.</typeparam>
/// <typeparam name="TInput">The platform input implementation.</typeparam>
public abstract class MinimapHostCore<TSurface, TRenderer, TViewport, TInput> : IWorkflowMinimap<TSurface>
    where TRenderer : class, IMinimapRenderer<TSurface>
    where TViewport : class, IMinimapViewportHost
    where TInput : class, IMinimapInputHost
{
    /// <summary>Creates the host from its platform layers.</summary>
    /// <param name="renderer">The layer that draws one minimap pass.</param>
    /// <param name="viewport">The layer that reports and applies scroll state.</param>
    /// <param name="input">The layer that reports pointer state and owns capture.</param>
    /// <exception cref="ArgumentNullException">A required layer is <see langword="null"/>.</exception>
    protected MinimapHostCore(TRenderer renderer, TViewport viewport, TInput input)
    {
        Renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        Viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
        Input = input ?? throw new ArgumentNullException(nameof(input));
    }

    /// <inheritdoc cref="IMinimapRenderer{TSurface}"/>
    public TRenderer Renderer { get; }

    /// <inheritdoc cref="IMinimapViewportHost"/>
    public TViewport Viewport { get; }

    /// <inheritdoc cref="IMinimapInputHost"/>
    public TInput Input { get; }

    IMinimapRenderer<TSurface> IWorkflowMinimap<TSurface>.Renderer => Renderer;
    IMinimapViewportHost IWorkflowMinimap<TSurface>.Viewport => Viewport;
    IMinimapInputHost IWorkflowMinimap<TSurface>.Input => Input;
}

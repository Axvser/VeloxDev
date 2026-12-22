namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Optional companion to <see cref="IWorkflowGridDecorator"/>: exposes the platform visual that paints
/// the floating ruler band so the adapter can host it inside the scroll viewer's chrome, above the
/// surface content and below the scroll bars.
/// </summary>
public interface IWorkflowGridDecoratorOverlay
{
    /// <summary>Platform visual that paints the ruler band, or <c>null</c> when the decorator paints no separate layer.</summary>
    object? RulerOverlay { get; }
}

using Demo.Workflow;

namespace VeloxDev.Core.Extension.Test;

/// <summary>
/// Creates the demo tree as a headless one: no <see cref="SynchronizationContext"/> is captured while it is built.
/// </summary>
/// <remarks>
/// The demo captures the context it was constructed on and posts every UI-visible write there. A test runner may
/// have one installed, and nothing pumps it, so rows and session fields stay queued after the command exits. A
/// test that drives the tree headlessly has to say so at construction time.
/// </remarks>
internal static class HeadlessDemo
{
    public static WorkflowDemoSession Create(string? scratchDirectory = null)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return WorkflowDemoSession.Create(scratchDirectory);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}

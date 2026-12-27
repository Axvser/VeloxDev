using VeloxDev.TimeLine;

namespace VeloxDev.WorkflowSystem;

internal sealed class SurfaceOverflowTicker : ITick
{
    private readonly WorkflowInput _input;

    public SurfaceOverflowTicker(WorkflowInput input) => _input = input;

    public void InitializeTick() { }
    public void CloseTick() { }
    public void InvokeAwake() { }
    public void InvokeStart() { }
    public void InvokeUpdate(FrameEventArgs e) { }
    public void InvokeLateUpdate(FrameEventArgs e) { }
    public void InvokeFixedUpdate(FrameEventArgs e) => _input.TickOverflowFromFixedUpdate();
    public void InvokeFixedBatch(FixedBatchEventArgs e) { }
}

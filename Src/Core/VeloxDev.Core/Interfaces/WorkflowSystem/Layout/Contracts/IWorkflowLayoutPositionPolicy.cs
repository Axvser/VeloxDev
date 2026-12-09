namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Decides whether a separation stage may apply a proposed position to one node.
/// </summary>
/// <remarks>
/// The policy is injected into the stage, not hard-coded there, so a stricter layering solution can register
/// its own rule. A stage always fixes hard violations regardless of the answer; the policy governs soft
/// alignment only.
/// </remarks>
public interface IWorkflowLayoutPositionPolicy
{
    /// <summary>Returns whether the proposed position should be applied.</summary>
    /// <param name="decision">The node, its current position, the proposal and the violation state.</param>
    bool ShouldApply(WorkflowLayoutPositionDecision decision);
}

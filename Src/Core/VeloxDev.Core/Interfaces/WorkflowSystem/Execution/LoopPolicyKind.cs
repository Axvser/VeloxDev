using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The loop termination behaviors a <see cref="LoopRegion"/> may select.
/// </summary>
public enum LoopPolicyKind
{
    /// <summary>Enter only while the loop condition holds.</summary>
    While = 0,

    /// <summary>Run the body once, then repeat while the loop condition holds.</summary>
    DoWhile = 1,

    /// <summary>Repeat a fixed number of iterations.</summary>
    FixedCount = 2,

    /// <summary>Repeat until the token bag for the region is empty.</summary>
    TokenUntilEmpty = 3,
}

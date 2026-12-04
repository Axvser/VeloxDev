namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// Marks the engine's own branch facade. The engine uses it to skip per-node checkpoint saves inside a fan-out;
// it is not a host-facing capability.
internal interface IBranchExecutionScope
{
}

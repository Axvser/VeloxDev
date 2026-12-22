namespace VeloxDev.WorkflowSystem;

/// <summary>Continues a tree virtual-link creation signal down the scope handler chain.</summary>
public delegate ILinkComponent TreeVirtualLinkNext(ITreeComponent tree);

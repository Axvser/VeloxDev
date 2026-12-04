namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>Optional session capability that issues the next shared log sequence number.</summary>
public interface INextSequence
{
    /// <summary>Returns the next sequence number. Implementations must be atomic across branches.</summary>
    int Next();
}

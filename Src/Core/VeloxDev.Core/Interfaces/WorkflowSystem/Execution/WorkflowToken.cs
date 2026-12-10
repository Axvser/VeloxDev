using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One flow of control through a general plan.
/// </summary>
/// <remarks>
/// Acyclic modes issue one token per entry with <see cref="Iteration"/> zero. A back edge issues a child token with
/// a new <see cref="TokenId"/>, the same <see cref="RootTokenId"/> and an incremented iteration. Redirect passes
/// are distinguished by <see cref="PassEpoch"/>.
/// </remarks>
/// <param name="TokenId">The unique identity of this token.</param>
/// <param name="RootTokenId">The token that entered the graph; shared by all descendants.</param>
/// <param name="Iteration">The loop iteration this token belongs to; zero outside loops.</param>
/// <param name="PassEpoch">The redirect pass this token belongs to.</param>
/// <param name="EdgeId">The edge that produced the token, or <c>-1</c> for an entry token.</param>
/// <param name="SourceNode">The node that produced the token, or <see langword="null"/> for an entry token.</param>
public readonly record struct WorkflowToken(
    long TokenId,
    long RootTokenId,
    int Iteration,
    int PassEpoch,
    int EdgeId,
    INodeComponent? SourceNode);

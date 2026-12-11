using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>The free-mode execution entries of a node helper.</summary>
/// <remarks>
/// <para>
/// Free (self-driving) mode and engine-signal mode share these entries. The framework wraps every node helper in
/// <see cref="NodeHelperSignalAdapter"/>, so a helper does not implement <see cref="IEngineSignalHandler"/> itself:
/// the adapter forwards each engine signal to the corresponding method here.
/// </para>
/// <para>
/// A <see langword="null"/> return means the helper has no opinion. The adapter reports
/// <see cref="EngineSignalResult.NotHandled"/> for it, and the engine applies its own default — including consulting
/// a host policy where one exists. <see cref="INodeHelper.ReceiveAsync"/> is the exception: the node has executed even
/// when it produced <see langword="null"/>, so the adapter always reports that drive as handled.
/// </para>
/// <para>
/// The interface is optional. A helper that implements only <see cref="INodeHelper"/> still receives
/// <see cref="INodeHelper.ReceiveAsync"/> through the adapter; every other signal stays <see cref="EngineSignalResult.NotHandled"/>.
/// <see cref="NodeHelper{T}"/> implements this interface with the no-op defaults below, so deriving from it is enough.
/// </para>
/// </remarks>
/// <seealso cref="NodeHelperSignalAdapter"/>
public interface INodeFreeMode
{
    /// <summary>Decides whether one edge may carry data in the current phase.</summary>
    /// <param name="sender">The sender slot.</param>
    /// <param name="receiver">The receiver slot.</param>
    /// <param name="value">The edge payload; <see langword="null"/> at compile time.</param>
    /// <param name="ct">The pipeline's cancellation token.</param>
    /// <returns><see langword="true"/> to allow, <see langword="false"/> to prune, or <see langword="null"/> for no opinion.</returns>
    Task<bool?> ValidateEdgeAsync(
        ISlotComponent sender,
        ISlotComponent receiver,
        object? value,
        CancellationToken ct);

    /// <summary>Chooses where a failing run continues.</summary>
    /// <param name="context">The runtime session.</param>
    /// <param name="ct">The pipeline's cancellation token.</param>
    /// <returns>The node to continue from, or <see langword="null"/> for no opinion.</returns>
    Task<INodeComponent?> ResolveRedirectAsync(IRuntimeContext context, CancellationToken ct);

    /// <summary>Returns the compile-time branch table when the node is a router.</summary>
    /// <param name="ct">The compile pipeline's cancellation token.</param>
    /// <returns>The branch table, or <see langword="null"/> when the node is not a router.</returns>
    Task<RouteTable?> GetRouteTableAsync(CancellationToken ct);

    /// <summary>Resolves the branch key the node selects.</summary>
    /// <param name="payload">The compile-time payload (<see langword="null"/>) or the runtime payload.</param>
    /// <param name="ct">The pipeline's cancellation token.</param>
    /// <returns>The route key, or <see langword="null"/> for no opinion.</returns>
    Task<object?> ResolveRouteKeyAsync(object? payload, CancellationToken ct);

    /// <summary>Returns the join policy the node wants when it is a join point.</summary>
    /// <returns>The policy, or <see langword="null"/> to let the compiler infer it.</returns>
    JoinPolicyKind? GetJoinPolicy();

    /// <summary>Returns the loop policy the node wants when it is a loop header.</summary>
    /// <returns>The policy, or <see langword="null"/> to let the compiler infer it.</returns>
    LoopPolicyOptions? GetLoopPolicy();

    /// <summary>Observes a pipeline event addressed to the node.</summary>
    /// <param name="observation">The observation.</param>
    /// <param name="ct">The pipeline's cancellation token.</param>
    Task OnPipelineObservedAsync(PipelineObservation observation, CancellationToken ct);
}

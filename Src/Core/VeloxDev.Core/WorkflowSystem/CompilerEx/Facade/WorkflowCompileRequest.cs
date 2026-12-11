using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The arguments of one <see cref="WorkflowEngine.CompileAsync(WorkflowCompileRequest, System.Threading.CancellationToken)"/>
/// call: what to compile, the role of the compiled node, the requested graph mode and the plan options.
/// </summary>
/// <remarks>
/// <para>
/// Exactly one of <see cref="Tree"/>, <see cref="Nodes"/> and <see cref="Node"/> selects the compilation source. A
/// tree compiles every currently valid entry point; a node batch compiles the open entry points among those nodes; a
/// single node compiles with <see cref="Role"/>.
/// </para>
/// <para>
/// <see cref="Mode"/> overrides <see cref="WorkflowCompileOptions.RequestedMode"/>; leaving both <see langword="null"/>
/// analyzes each graph and emits the detected mode's plan.
/// </para>
/// </remarks>
public sealed record WorkflowCompileRequest
{
    /// <summary>The tree whose valid entry points are compiled; mutually exclusive with the other sources.</summary>
    public ITreeComponent? Tree { get; init; }

    /// <summary>The candidate nodes; only open <see cref="ICompileEntryPoint"/> nodes are compiled.</summary>
    public IReadOnlyList<INodeComponent>? Nodes { get; init; }

    /// <summary>The single node to compile; its role is <see cref="Role"/>.</summary>
    public INodeComponent? Node { get; init; }

    /// <summary>
    /// The role of <see cref="Node"/>. A <see cref="Tree"/> or <see cref="Nodes"/> request compiles every entry with
    /// <see cref="CompileRole.Root"/> and rejects any other value with an <see cref="ArgumentException"/>.
    /// </summary>
    public CompileRole Role { get; init; } = CompileRole.Root;

    /// <summary>Overrides <see cref="WorkflowCompileOptions.RequestedMode"/> when set.</summary>
    public GraphMode? Mode { get; init; }

    /// <summary>The plan-compilation options; <see langword="null"/> uses the defaults.</summary>
    public WorkflowCompileOptions? Options { get; init; }

    /// <summary>Overrides the compile-time route key query.</summary>
    public Func<INodeComponent, Task<object?>>? RouteKeyResolver { get; init; }

    /// <summary>Called on every <see cref="CompileContext"/> before the compiler uses it.</summary>
    public Action<CompileContext>? ConfigureContext { get; init; }

    /// <summary>Creates a request that compiles every valid entry point on <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree whose valid entry points are compiled.</param>
    /// <param name="options">The plan-compilation options; <see langword="null"/> uses the defaults.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    public static WorkflowCompileRequest ForTree(
        ITreeComponent tree, WorkflowCompileOptions? options = null)
        => new() { Tree = tree ?? throw new ArgumentNullException(nameof(tree)), Options = options };

    /// <summary>Creates a request that compiles the open entry points among <paramref name="nodes"/>.</summary>
    /// <param name="nodes">The candidate nodes.</param>
    /// <param name="options">The plan-compilation options; <see langword="null"/> uses the defaults.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is <see langword="null"/>.</exception>
    public static WorkflowCompileRequest ForNodes(
        IReadOnlyList<INodeComponent> nodes, WorkflowCompileOptions? options = null)
        => new() { Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes)), Options = options };

    /// <summary>Creates a request that compiles one node in <paramref name="role"/>.</summary>
    /// <param name="node">The node to compile.</param>
    /// <param name="role">Whether the node is the root or the result terminal.</param>
    /// <param name="options">The plan-compilation options; <see langword="null"/> uses the defaults.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public static WorkflowCompileRequest ForNode(
        INodeComponent node, CompileRole role = CompileRole.Root, WorkflowCompileOptions? options = null)
        => new() { Node = node ?? throw new ArgumentNullException(nameof(node)), Role = role, Options = options };
}

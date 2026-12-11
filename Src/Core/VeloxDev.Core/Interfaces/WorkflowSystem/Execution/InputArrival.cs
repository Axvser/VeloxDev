namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One delivery into a node: which source and edge carried it, and the payload that arrived.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="Source"/> of <see langword="null"/> marks an entry seed: the drive started at the node itself and
/// no upstream node produced the value.
/// </para>
/// <para>
/// The parameterless state is a valid entry seed, so an archive reader can construct the struct before it knows
/// which members it has.
/// </para>
/// </remarks>
public readonly record struct InputArrival
{
    private readonly string? _edgeKey;

    /// <summary>Creates an arrival.</summary>
    /// <param name="source">The node that produced the value, or <see langword="null"/> for an entry seed.</param>
    /// <param name="edgeId">The plan edge id that carried the value, or <c>-1</c> for an entry seed.</param>
    /// <param name="edgeKey">The stable edge key; ignored when <see langword="null"/>.</param>
    /// <param name="value">The value delivered on the edge.</param>
    /// <param name="token">The token that carried the value, when the drive is token-scoped.</param>
    /// <param name="iteration">The loop iteration the arrival belongs to; zero outside loops.</param>
    /// <param name="isBackEdge">Whether the arrival travelled a back edge.</param>
    public InputArrival(
        INodeComponent? source = null,
        int edgeId = 0,
        string? edgeKey = null,
        object? value = null,
        WorkflowToken? token = null,
        int iteration = 0,
        bool isBackEdge = false)
    {
        _edgeKey = edgeKey;
        Source = source;
        EdgeId = edgeId;
        Value = value;
        Token = token;
        Iteration = iteration;
        IsBackEdge = isBackEdge;
    }

    /// <summary>The node that produced the value, or <see langword="null"/> for an entry seed.</summary>
    public INodeComponent? Source { get; init; }

    /// <summary>The plan edge id that carried the value, or <c>-1</c> for an entry seed.</summary>
    public int EdgeId { get; init; }

    /// <summary>The stable edge key, or an empty string for an entry seed.</summary>
    /// <remarks>
    /// The getter never returns <see langword="null"/> so a default-constructed arrival stays safe to consume.
    /// </remarks>
    public string EdgeKey
    {
        get => _edgeKey ?? string.Empty;
        init => _edgeKey = value;
    }

    /// <summary>The value delivered on the edge.</summary>
    public object? Value { get; init; }

    /// <summary>The token that carried the value, when the drive is token-scoped.</summary>
    public WorkflowToken? Token { get; init; }

    /// <summary>The loop iteration the arrival belongs to; zero outside loops.</summary>
    public int Iteration { get; init; }

    /// <summary>Whether the arrival travelled a back edge.</summary>
    public bool IsBackEdge { get; init; }
}

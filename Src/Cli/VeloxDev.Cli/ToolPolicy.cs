namespace VeloxDev.Cli;

/// <summary>
/// The immutable allow/deny/read-only policy applied to the MCP tool surface. Name matching is case-insensitive.
/// <para>
/// It is consulted twice: when the tool list is built (so a denied tool is not advertised) and again when a call
/// arrives (so a stale client schema cannot invoke something the operator removed).
/// </para>
/// </summary>
internal sealed class ToolPolicy
{
    private readonly HashSet<string> _allowed;
    private readonly HashSet<string> _denied;

    public ToolPolicy(bool readOnly, IEnumerable<string> allowed, IEnumerable<string> denied)
    {
        ReadOnly = readOnly;
        _allowed = new HashSet<string>(allowed, StringComparer.OrdinalIgnoreCase);
        _denied = new HashSet<string>(denied, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether the read-only profile is in force.</summary>
    public bool ReadOnly { get; }

    /// <summary>The explicit allowlist, or empty when every tool is a candidate.</summary>
    public IReadOnlyCollection<string> Allowed => _allowed;

    /// <summary>Tools removed regardless of the allowlist.</summary>
    public IReadOnlyCollection<string> Denied => _denied;

    /// <summary>Builds the policy from the parsed command line.</summary>
    public static ToolPolicy FromOptions(CliOptions options)
        => new(options.ReadOnly, options.AllowedTools, options.DeniedTools);

    /// <summary>
    /// Whether a tool may be registered and invoked. <paramref name="readOnly"/> is the tool's own classification,
    /// which the read-only profile requires to be true.
    /// </summary>
    public bool IsAllowed(string name, bool readOnly)
    {
        if (_denied.Contains(name)) return false;
        if (_allowed.Count > 0 && !_allowed.Contains(name)) return false;
        return !ReadOnly || readOnly;
    }

    /// <summary>The policy as the JSON an operator sees from <c>GetCapabilities</c>.</summary>
    public object Describe() => new
    {
        readOnly = ReadOnly,
        allowedTools = _allowed.Count == 0 ? null : _allowed.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
        deniedTools = _denied.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
    };
}

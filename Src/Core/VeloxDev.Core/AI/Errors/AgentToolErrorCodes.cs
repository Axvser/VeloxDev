namespace VeloxDev.AI;

/// <summary>Stable machine-readable codes for <see cref="AgentToolError"/>.</summary>
public static class AgentToolErrorCodes
{
    /// <summary>The arguments supplied to the tool or operation are invalid.</summary>
    public const string InvalidArgument = "invalid_argument";

    /// <summary>The requested component or value was not found.</summary>
    public const string NotFound = "not_found";

    /// <summary>The target is not mounted in a workflow tree.</summary>
    public const string NotMounted = "not_mounted";

    /// <summary>The target exists but is not ready for the requested operation.</summary>
    public const string NotReady = "not_ready";

    /// <summary>The target is in a state that does not allow the request.</summary>
    public const string InvalidState = "invalid_state";

    /// <summary>The request is not supported by the target or configuration.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>The host policy disabled the capability.</summary>
    public const string PolicyDisabled = "policy_disabled";

    /// <summary>A permission rule or mode denied the call.</summary>
    public const string NotAllowed = "not_allowed";

    /// <summary>The user did not approve the call.</summary>
    public const string NotApproved = "not_approved";

    /// <summary>A call budget or token cap has been reached.</summary>
    public const string BudgetExhausted = "budget_exhausted";

    /// <summary>The framework or a validation rule rejected a connection.</summary>
    public const string ConnectionRejected = "connection_rejected";

    /// <summary>The expected version or fingerprint no longer matches the value.</summary>
    public const string Stale = "stale";

    /// <summary>The operation was cancelled by its owner.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>A session interceptor failed before the tool could run.</summary>
    public const string InterceptionFailed = "interception_failed";

    /// <summary>The operation failed without a more specific code.</summary>
    public const string Failed = "failed";

    /// <summary>An unexpected exception escaped the tool body.</summary>
    public const string Unexpected = "unexpected";
}

namespace VeloxDev.AI.Tools;

/// <summary>Which call budget a tool spends.</summary>
public enum AgentToolBudgetBucket
{
    /// <summary>Charged to the read-only call budget.</summary>
    Read,

    /// <summary>Charged to the mutation call budget.</summary>
    Write,

    /// <summary>Never charged and never refused by call-count limits.</summary>
    None,
}

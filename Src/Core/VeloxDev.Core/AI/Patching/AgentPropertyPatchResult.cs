using System.Collections.Generic;

namespace VeloxDev.AI;

/// <summary>The per-property outcome of one agent property patch.</summary>
/// <param name="Items">The item outcomes in patch order.</param>
public sealed record AgentPropertyPatchResult(IReadOnlyList<AgentPropertyPatchItem> Items)
{
    /// <summary>The number of properties written successfully.</summary>
    public int SuccessCount
    {
        get
        {
            var count = 0;
            foreach (var item in Items)
                if (item.Status == "ok") count++;
            return count;
        }
    }

    /// <summary>The number of properties in the patch.</summary>
    public int Total => Items.Count;

    /// <summary>A concise summary of the patch result.</summary>
    public string Message => $"{SuccessCount}/{Total} properties patched.";
}

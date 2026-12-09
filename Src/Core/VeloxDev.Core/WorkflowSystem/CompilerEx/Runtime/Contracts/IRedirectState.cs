using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>The redirect and terminal-state flags owned by the current drive.</summary>
public interface IRedirectState
{
    /// <summary>Whether this drive reported a warning or an error.</summary>
    bool RedirectRequested { get; set; }

    /// <summary>Whether the flow ended early with an error that no redirect contract could place.</summary>
    bool EndedWithError { get; set; }

    /// <summary>The engine-requested redirect target Order for the next pass.</summary>
    int? PendingRedirectTarget { get; set; }

    /// <summary>The re-run target Order of the current pass.</summary>
    int? ActiveRedirectTarget { get; set; }
}

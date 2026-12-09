using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base link event handler that ignores every event.</summary>
public abstract class LinkScopeEventsBase : ILinkScopeEvents
{
    /// <inheritdoc />
    public virtual void CurveChanged(ILinkComponent link) { }
}

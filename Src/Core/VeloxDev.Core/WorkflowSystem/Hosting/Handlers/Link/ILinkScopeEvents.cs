using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Graph-scoped link event subscription.</summary>
public interface ILinkScopeEvents
{
    /// <summary>Called after the link curve changed.</summary>
    void CurveChanged(ILinkComponent link);
}

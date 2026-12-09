using VeloxDev.AI;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>The behaviour behind an <see cref="ILinkComponent"/>.</summary>
public interface ILinkHelper : IWorkflowHelper
{
    /// <summary>Attaches this helper to <paramref name="link"/>.</summary>
    public void Install(ILinkComponent link);

    /// <summary>Detaches this helper from <paramref name="link"/>.</summary>
    public void Uninstall(ILinkComponent link);

    /// <summary>Deletes this link.</summary>
    public void Delete();
}

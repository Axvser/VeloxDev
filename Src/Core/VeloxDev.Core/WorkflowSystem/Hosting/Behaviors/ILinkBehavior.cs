namespace VeloxDev.WorkflowSystem;


/// <summary>Optional graph-scoped behaviour attached to a link helper after it is installed.</summary>
public interface ILinkBehavior
{
    /// <summary>Called once after the link helper is installed.</summary>
    void Attach(ILinkHelper helper, ILinkComponent link);

    /// <summary>Called once before the link helper is uninstalled.</summary>
    void Detach(ILinkHelper helper, ILinkComponent link);
}

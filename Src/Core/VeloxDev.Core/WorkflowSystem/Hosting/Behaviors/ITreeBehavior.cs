namespace VeloxDev.WorkflowSystem;


/// <summary>Optional graph-scoped behaviour attached to a tree helper after it is installed.</summary>
public interface ITreeBehavior
{
    /// <summary>Called once after the tree helper is installed.</summary>
    void Attach(ITreeHelper helper, ITreeComponent tree);

    /// <summary>Called once before the tree helper is uninstalled.</summary>
    void Detach(ITreeHelper helper, ITreeComponent tree);
}

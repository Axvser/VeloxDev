namespace VeloxDev.WorkflowSystem.StandardEx;

internal sealed class NodeMoveEntry(INodeComponent node, Anchor from)
{
    public INodeComponent Node { get; } = node;
    public Anchor From { get; } = from;
    public Anchor? To { get; set; }
}

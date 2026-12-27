using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;


// 单棵树的虚拟化缓冲。Clear 会清掉元素引用，所以两趟之间不会把上一趟的节点/连线留在内存里；
// HashSet 经 Clear 后重新插入仍按插入序枚举，可见集顺序与每趟新建集合时逐位一致。
internal sealed class VirtualizationScratch
{
    internal readonly List<NodeBoundsProvider> NodeProviders = [];
    internal readonly List<NodePairBoundsProvider> AgentBounds = [];
    // 多个查询区（当前视口、预取基准、预取目标）合并后的节点对；各区共享一部分节点对时只保留首次出现。
    internal readonly List<NodePairBoundsProvider> AllAgentBounds = [];
    internal readonly HashSet<NodePairBoundsProvider> AllPairs = [];
    internal readonly List<NodePairBoundsProvider> DirectPairs = [];
    internal readonly HashSet<NodePairBoundsProvider> SeenPairs = [];
    internal readonly HashSet<INodeComponent> SeenNodes = [];
    // 与可见集/期望集原来的比较器保持一致：组件按引用身份去重。
    internal readonly HashSet<INodeComponent> VisibleNodes =
        new(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
    internal readonly List<IWorkflowComponent> DesiredItems = [];
    internal readonly HashSet<IWorkflowComponent> DesiredSet =
        new(WorkflowReferenceEqualityComparer<IWorkflowComponent>.Instance);
    // 追加缺失项时对齐 ObservableCollection.Contains 的默认比较器。
    internal readonly HashSet<IWorkflowComponent> ExistingItems = [];
    // 扩张层的前沿：两层 List 每层互换角色。
    internal List<INodeComponent> Frontier = [];
    internal List<INodeComponent> NextFrontier = [];
}

using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 拓扑快照里的一条边。它是编译期的结构事实，不带运行期 Id/Key —— 那些由计划发射器分配。
internal readonly record struct TopologyEdge(
    INodeComponent Sender,
    INodeComponent Receiver,
    ISlotComponent? SenderSlot,
    ISlotComponent? ReceiverSlot,
    object? RouteKey,
    bool IsConditional);

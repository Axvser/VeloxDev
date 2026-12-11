using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 通用执行器交给 RuntimeValidateEdge 的访问上下文：一条边、两端槽与将要走的载荷。
// 独立小对象而不是复用会话：并行分支不能互相覆盖 Sender/Receiver。
internal sealed class PlanAccessContext : IAccessContext
{
    public PlanAccessContext(ISlotComponent? sender, ISlotComponent? receiver, object? value)
    {
        Sender = sender;
        Receiver = receiver;
        Value = value;
    }

    public bool IsCompilePhase => false;

    public ISlotComponent? Sender { get; }

    public ISlotComponent? Receiver { get; }

    public object? Value { get; }
}

using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 诊断文本里的节点名：Probe/示例节点通常重写 ToString 给出可读名；没有重写的退回类型名。
// 不用 GetType().Name 一处写死，是因为测试与 demo 的节点类型全叫 ProbeNode，分不清是哪条边的端点。
internal static class GraphDiagnosticText
{
    public static string Describe(INodeComponent? node)
    {
        if (node is null) return "(null)";

        var text = node.ToString();
        if (string.IsNullOrWhiteSpace(text) ||
            string.Equals(text, node.GetType().Name, System.StringComparison.Ordinal) ||
            string.Equals(text, node.GetType().FullName, System.StringComparison.Ordinal))
        {
            return node.GetType().Name;
        }

        return text;
    }

    public static string DescribeEdge(INodeComponent sender, INodeComponent receiver)
        => Describe(sender) + "->" + Describe(receiver);
}

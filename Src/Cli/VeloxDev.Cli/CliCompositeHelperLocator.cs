using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

// 多个节点库各报各的 locator；容器 helper 只问一个服务，所以这里按注册顺序取第一个非空答案。
internal sealed class CliCompositeHelperLocator(IReadOnlyList<IHelperLocator> locators) : IHelperLocator
{
    public ITreeHelper? LocateTree(ITreeComponent tree) => First(locator => locator.LocateTree(tree));

    public INodeHelper? LocateNode(INodeComponent node) => First(locator => locator.LocateNode(node));

    public ISlotHelper? LocateSlot(ISlotComponent slot) => First(locator => locator.LocateSlot(slot));

    public ILinkHelper? LocateLink(ILinkComponent link) => First(locator => locator.LocateLink(link));

    private T? First<T>(Func<IHelperLocator, T?> locate) where T : class
    {
        foreach (var locator in locators)
        {
            var found = locate(locator);
            if (found is not null) return found;
        }

        return null;
    }
}

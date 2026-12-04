using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// Truncated archive documents must fail loudly, not deserialize into a silently smaller graph.
/// </summary>
[TestClass]
public sealed class SerializerCorruptionTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Fifty truncation points across a 100-node document either throw or return the whole graph; a non-null
    /// graph with fewer nodes is silent data loss.
    /// </summary>
    [TestMethod]
    public void TruncatedDocuments_NeverProduceASilentlyPartialGraph()
    {
        const int nodes = 100;
        var document = BuildTree(nodes).Serialize();
        var failures = new List<string>();
        var points = 0;
        var step = Math.Max(1, document.Length / 50);

        for (var cut = 1; cut < document.Length; cut += step)
        {
            points++;
            var truncated = document[..cut];
            try
            {
                var restored = VeloxJsonSerializer.Deserialize<TreeDefaultViewModel>(truncated);
                if (restored is not null && restored.Nodes.Count != nodes)
                {
                    failures.Add($"cut at {cut}/{document.Length}: returned {restored.Nodes.Count} nodes");
                }
            }
            catch (Exception)
            {
                // 明确报错是允许的结果；静默少节点才是失败。
            }
        }

        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures.Take(5)));
        TestContext.WriteLine($"truncation points={points}, document={document.Length} chars");
    }

    private static TreeDefaultViewModel BuildTree(int count)
    {
        var tree = new TreeDefaultViewModel();
        for (var index = 0; index < count; index++)
        {
            var node = new NodeDefaultViewModel();
            tree.GetHelper().CreateNode(node);
            node.Anchor = new Anchor((index % 10) * 200d, (index / 10) * 120d, 0);
            node.Size = new Size(160d, 80d);
            node.CreateSlotCommand.Execute(new SlotDefaultViewModel { Channel = SlotChannel.OneBoth });
        }

        return tree;
    }
}

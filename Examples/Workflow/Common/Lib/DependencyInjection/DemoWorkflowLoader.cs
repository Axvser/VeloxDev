using System;
using System.Text.Json;
using Demo.ViewModels;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace Demo.DependencyInjection;

/// <summary>Restores the demo's own tree type; the library fallback would produce a plain <c>TreeDefaultViewModel</c>.</summary>
/// <param name="target">The tree to fill in place, or <see langword="null"/> to build a new one.</param>
/// <remarks>
/// With a <paramref name="target"/> the document is read into that existing tree instead of replacing it. The
/// Agent's <c>LoadWorkflow</c> then leaves the canvas, the scope and the selection keyed to the same instance;
/// replacing the tree would hand the host a graph the user is not looking at.
/// </remarks>
public sealed class DemoWorkflowLoader(ITreeComponent? target = null) : IWorkflowLoader
{
    /// <inheritdoc />
    public ITreeComponent Load(string document)
    {
        if (target is not TreeViewModel tree)
            return ViewModelSerializer.Deserialize<TreeViewModel>(document)
                   ?? throw new InvalidOperationException("The demo workflow loader returned null.");

        // Parse before touching the live tree: a malformed document must not leave the canvas empty.
        // 用通用 JSON 解析器：归档格式自己的 VeloxJsonValue.Parse 不认 $ref，不能当校验器。
        using var probe = JsonDocument.Parse(document, new JsonDocumentOptions { MaxDepth = 4096 });

        tree.Nodes.Clear();
        tree.Links.Clear();
        tree.LinksMap.Clear();
        tree.ExecutionLog.Clear();

        VeloxJsonSerializer.Populate(tree, document, typeof(TreeViewModel));

        // 文档里的聊天记录不属于这条正在跑的会话；清掉后让转录重新投影出当前对话。
        tree.AgentLog.Clear();
        tree.AgentMessages.Clear();
        tree.RebuildConversationFromTranscript();

        return tree;
    }
}

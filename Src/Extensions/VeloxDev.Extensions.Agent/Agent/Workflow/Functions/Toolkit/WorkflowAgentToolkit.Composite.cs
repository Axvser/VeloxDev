using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    // ────────────────────────── Composite Functions (reduce round-trips) ──────────────────────────

    [Description("Connects two slots by property names on their owning nodes. No need to resolve slot IDs first. For collection properties, specify the index. Example: ConnectByProperty(senderNodeIndex: 0, senderProperty: \"OutputSlot\", receiverNodeIndex: 1, receiverProperty: \"InputSlot\").")]
    private async Task<string> ConnectByProperty(
        [Description("Sender node index.")] int senderNodeIndex,
        [Description("Sender slot property name, e.g. 'OutputSlot', 'OutputSlots'.")] string senderProperty,
        [Description("Receiver node index.")] int receiverNodeIndex,
        [Description("Receiver slot property name, e.g. 'InputSlot'.")] string receiverProperty,
        [Description("For sender collection properties, the zero-based index. Default 0.")] int senderCollectionIndex = 0,
        [Description("For receiver collection properties, the zero-based index. Default 0.")] int receiverCollectionIndex = 0,
        CancellationToken cancellationToken = default)
    {
        var senderSlot = ResolveSlotFromProperty(senderNodeIndex, senderProperty, senderCollectionIndex);
        if (senderSlot == null) return Error($"Cannot resolve sender slot: node={senderNodeIndex}, prop={senderProperty}[{senderCollectionIndex}].");
        var receiverSlot = ResolveSlotFromProperty(receiverNodeIndex, receiverProperty, receiverCollectionIndex);
        if (receiverSlot == null) return Error($"Cannot resolve receiver slot: node={receiverNodeIndex}, prop={receiverProperty}[{receiverCollectionIndex}].");

        await SendReceiveAsync(senderSlot, receiverSlot, cancellationToken);

        bool connected = VerifyConnection(senderSlot, receiverSlot);
        if (!connected)
            return ConnectionRejected(senderSlot, receiverSlot,
                $"[{senderNodeIndex}].{senderProperty}", $"[{receiverNodeIndex}].{receiverProperty}");
        return Ok($"Connected [{senderNodeIndex}].{senderProperty}→[{receiverNodeIndex}].{receiverProperty}.");
    }




    [Description("Returns the whole graph — nodes, slots and visible links — in one call. maxNodes limits the node list; links are kept only when both endpoints are included. 0 = all. Check 'truncated' and 'totalNodes' before assuming the graph is complete.")]
    private string GetFullTopology(
        [Description("Maximum nodes to return, from the start of the node list. 0 = all.")] int maxNodes = 0)
    {
        var nodeCount = maxNodes > 0 ? Math.Min(maxNodes, Tree.Nodes.Count) : Tree.Nodes.Count;
        var included = new HashSet<string>(StringComparer.Ordinal);
        var nodesArr = new VeloxJsonArray();
        for (int i = 0; i < nodeCount; i++)
        {
            var node = Tree.Nodes[i];
            included.Add(GetComponentId(node));
            var slotPropertyMap = BuildSlotPropertyMap(node);
            var nodeObj = new VeloxJsonObject
            {
                ["i"] = i,
                ["id"] = GetComponentId(node),
                ["t"] = node.GetType().Name,
            };
            AppendScalarProperties(nodeObj, node);

            var slotsArr = new VeloxJsonArray();
            for (int s = 0; s < node.Slots.Count; s++)
            {
                var slot = node.Slots[s];
                var slotObj = new VeloxJsonObject
                {
                    ["si"] = s,
                    ["id"] = GetComponentId(slot),
                    ["ch"] = slot.Channel.ToString(),
                };
                if (slotPropertyMap.TryGetValue(slot, out var propName))
                    slotObj["prop"] = propName;
                slotsArr.Add(slotObj);
            }
            nodeObj["slots"] = slotsArr;
            nodesArr.Add(nodeObj);
        }

        var linksArr = new VeloxJsonArray();
        foreach (var link in Tree.Links)
        {
            if (!link.IsVisible) continue;
            var senderId = link.Sender != null ? GetComponentId(link.Sender) : null;
            var receiverId = link.Receiver != null ? GetComponentId(link.Receiver) : null;
            if (nodeCount < Tree.Nodes.Count &&
                (senderId is null || receiverId is null || !included.Contains(senderId) || !included.Contains(receiverId)))
                continue;
            linksArr.Add(new VeloxJsonObject
            {
                ["id"] = GetComponentId(link),
                ["sid"] = senderId,
                ["rid"] = receiverId,
            });
        }

        return new VeloxJsonObject
        {
            ["totalNodes"] = Tree.Nodes.Count,
            ["returnedNodes"] = nodesArr.Count,
            ["truncated"] = nodesArr.Count < Tree.Nodes.Count,
            ["nodes"] = nodesArr,
            ["links"] = linksArr,
        }.ToJson();
    }

    /// <summary>
    /// Resolves a slot instance from node index + property name + optional collection index.
    /// Supports direct slot properties, plain slot collections, and SlotEnumerator (IConditionalSlotProvider) properties.
    /// For SlotEnumerator properties <paramref name="collectionIndex"/> selects the slot by Items[i].Slot.
    /// Returns null if not found.
    /// </summary>
    private ISlotComponent? ResolveSlotFromProperty(int nodeIndex, string propertyName, int collectionIndex = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out _) || node == null) return null;
        var prop = FindProperty(node, propertyName);
        if (prop is null || !prop.Value.CanRead) return null;

        if (prop.Value.HoldsASingleSlot(node))
            return prop.Value.Get(node) as ISlotComponent;

        if (prop.Value.IsSlotEnumerator)
        {
            if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator) return null;
            if (collectionIndex < 0 || collectionIndex >= enumerator.Slots.Count) return null;

            return enumerator.Slots[collectionIndex].Slot;
        }

        if (prop.Value.IsSlotCollection)
        {
            if (prop.Value.Get(node) is not IList col || collectionIndex < 0 || collectionIndex >= col.Count)
                return null;
            return col[collectionIndex] as ISlotComponent;
        }
        return null;
    }

    /// <summary>
    /// Raises <c>Anchor</c>/<c>Size</c> PropertyChanged so the platform's slot layout behavior
    /// re-syncs slot anchor positions after slots changed on a node with
    /// <see cref="SlotEnumerator{TSlot}"/> properties. Unlike the old ±0.5px move nudge, this is
    /// non-mutating: it produces NO undo entries and leaves the node geometry untouched.
    /// </summary>
    private static void RefreshSlotAnchors(INodeComponent node)
    {
        node.OnPropertyChanged(nameof(node.Anchor));
        node.OnPropertyChanged(nameof(node.Size));
    }

    private static bool HasSlotEnumerator(INodeComponent node)
        => PropertiesOf(node).Any(static p => p.IsSlotEnumerator);

    /// <summary>
    /// Verifies a SlotEnumerator is actually installed on the given node before mutating it.
    /// Uninstalled enumerators make <c>SetSelector</c> a silent no-op, so we surface it as an
    /// explicit error instead (matching the framework's no-silent-failures contract).
    /// </summary>
    private static bool IsEnumeratorInstalled(object enumerator, INodeComponent node)
        => enumerator is IConditionalSlotProvider provider && ReferenceEquals(provider.Parent, node);

    /// <summary>
    /// Switches a SlotEnumerator's selector through Core's non-generic <c>IConditionalSlotProvider</c> view.
    /// </summary>
    /// <remarks>
    /// The enumerator is generic, so a caller holding one as an object cannot name its slot type — the
    /// non-generic interface is what makes this an ordinary call instead of a reflective lookup of
    /// <c>SetSelector</c> on whichever <c>IConditionalSlotProvider&lt;T&gt;</c> the concrete type implements.
    /// </remarks>
    private static void InvokeSetSelector(object enumerator, object? selector)
    {
        if (enumerator is not IConditionalSlotProvider provider)
            throw new InvalidOperationException($"'{AgentTypeNames.SimpleOf(enumerator)}' does not implement IConditionalSlotProvider<T>.");

        provider.SetSelector(selector);
    }

    private static void RefreshSlotAnchorsIfEnumSlotNode(INodeComponent node)
    {
        if (HasSlotEnumerator(node))
            RefreshSlotAnchors(node);
    }

    /// <summary>
    /// Checks whether a connection was actually established between two slots
    /// by verifying the link exists in <see cref="ITreeComponent.LinksMap"/>.
    /// The framework may silently reject connections due to channel incompatibility,
    /// same-node constraint, or developer-overridden <c>ValidateConnection</c>.
    /// </summary>
    private bool VerifyConnection(ISlotComponent sender, ISlotComponent receiver)
    {
        return Tree.LinksMap.TryGetValue(sender, out var dic) && dic.ContainsKey(receiver);
    }

    /// <summary>
    /// Builds a structured error response when a connection is rejected by the framework,
    /// including diagnostic hints about the likely rejection reason.
    /// </summary>
    private string ConnectionRejected(
        ISlotComponent sender, ISlotComponent receiver,
        string senderLabel, string receiverLabel,
        Dictionary<string, object?>? extra = null)
    {
        var reasons = new List<string>();
        if (sender.Parent != null && receiver.Parent != null && sender.Parent == receiver.Parent)
            reasons.Add("same-node connection is not allowed");
        if (!sender.Channel.HasFlag(SlotChannel.OneTarget) &&
            !sender.Channel.HasFlag(SlotChannel.MultipleTargets) &&
            !sender.Channel.HasFlag(SlotChannel.OneBoth) &&
            !sender.Channel.HasFlag(SlotChannel.MultipleBoth))
            reasons.Add($"sender channel '{sender.Channel}' cannot send");
        if (!receiver.Channel.HasFlag(SlotChannel.OneSource) &&
            !receiver.Channel.HasFlag(SlotChannel.MultipleSources) &&
            !receiver.Channel.HasFlag(SlotChannel.OneBoth) &&
            !receiver.Channel.HasFlag(SlotChannel.MultipleBoth))
            reasons.Add($"receiver channel '{receiver.Channel}' cannot receive");
        if (reasons.Count == 0)
            reasons.Add("developer ValidateConnection rule or channel capacity limit");

        var details = extra is null
            ? new Dictionary<string, object?>()
            : new Dictionary<string, object?>(extra);
        details["reasons"] = reasons;
        details["hint"] = "Do NOT retry the same connection. Check slot channels and ValidateConnection rules, or choose different slots.";

        throw new AgentToolException(
            AgentToolErrorCodes.ConnectionRejected,
            $"Connection {senderLabel}→{receiverLabel} was rejected by the framework.",
            details);
    }

    /// <summary>
    /// Dispatches a command and waits until it actually completes. <c>ExecuteAsync</c> is fire-and-forget, so
    /// without this the Agent could never observe when node work really finished.
    /// Throws on failure so the caller can return a structured error.
    /// </summary>
    private static async Task WaitForCommandAsync(IVeloxCommand command, object? parameter, CancellationToken ct, int? timeoutMs = null)
    {
        if (timeoutMs is not int ms || ms <= 0)
        {
            var plain = await command.ExecuteAndWaitAsync(parameter, ct).ConfigureAwait(false);
            ThrowIfBad(plain);
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ms);
        try
        {
            var completion = await command.ExecuteAndWaitAsync(parameter, timeoutCts.Token).ConfigureAwait(false);

            if (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                throw new TimeoutException($"The command did not finish within {ms} ms.");

            ThrowIfBad(completion);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The command may surface its cancellation as an exception instead of a Canceled completion. Without
            // this translation the timeout reads as "the node cancelled" and the caller cannot tell the two apart.
            throw new TimeoutException($"The command did not finish within {ms} ms.");
        }
    }

    private static void ThrowIfBad(CommandCompletion completion)
    {
        if (completion.Exception is not null)
        {
            throw completion.Exception;
        }

        if (completion.Outcome == CommandOutcome.Refused)
        {
            // 以前这一支会永久挂起：被 Lock 挡下的调用不发 Exited，等待者永远等不到。
            // 抛出去是把「永远等不到」换成一句能返回给 Agent 的话。
            throw new OperationCanceledException("The command was refused because it is locked.");
        }

        // Canceled 照常返回：被中断的运行是「跑过了，结果是被取消」，不是失败 ——
        // Agent 要能从一次自己停掉的运行里接着往下走。这与旧的 Exited 语义一致。
    }

    /// <summary>
    /// Dispatches the tree's Send then Receive connection commands and awaits both completions, so a
    /// connection tool returns only after the connection is actually created.
    /// </summary>
    private async Task SendReceiveAsync(ISlotComponent sender, ISlotComponent receiver, CancellationToken ct)
        => await Task.WhenAll(
            Tree.SendConnectionCommand.ExecuteAndWaitAsync(sender, ct),
            Tree.ReceiveConnectionCommand.ExecuteAndWaitAsync(receiver, ct)).ConfigureAwait(false);

    /// <summary>
    /// Applies a set of anchor changes as a SINGLE undoable action and waits until the anchors are
    /// actually applied. A human performs a layout gesture once, so the Agent tool must produce exactly
    /// one undo entry for the whole layout. Nodes whose anchor already equals the target are excluded,
    /// so an alignment/layout that doesn't actually move anything does not create a no-op undo entry.
    /// </summary>
    private static string FormatPatchResult(AgentPropertyPatchResult result)
    {
        var details = new VeloxJsonArray();
        foreach (var item in result.Items)
        {
            var obj = new VeloxJsonObject
            {
                ["property"] = item.Property,
                ["status"] = item.Status,
            };
            if (item.Reason is not null) obj["reason"] = item.Reason;
            details.Add(obj);
        }

        if (result.Total > 0 && result.SuccessCount == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.InvalidArgument,
                result.Message,
                new Dictionary<string, object?> { ["items"] = details });

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["message"] = result.Message,
            ["details"] = details,
        }.ToJson(VeloxJsonFormat.Compact);
    }

    private static string Ok(string message) => new VeloxJsonObject { ["status"] = "ok", ["message"] = message }.ToJson();
    private static string Error(string message) => throw new AgentToolException(AgentToolErrorCodes.Failed, message);
}

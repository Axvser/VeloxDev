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
    // ────────────────────────── Connection Management ──────────────────────────

    [Description("Removes a connection between two slots by their runtime IDs.")]
    private async Task<string> DisconnectSlotsById(
        [Description("Runtime ID of the sender slot.")] string senderSlotId,
        [Description("Runtime ID of the receiver slot.")] string receiverSlotId,
        CancellationToken cancellationToken = default)
    {
        if (FindComponentById(senderSlotId) is not ISlotComponent sender) return Error($"Sender slot '{senderSlotId}' not found.");
        if (FindComponentById(receiverSlotId) is not ISlotComponent receiver) return Error($"Receiver slot '{receiverSlotId}' not found.");

        if (Tree.LinksMap.TryGetValue(sender, out var dic) && dic.TryGetValue(receiver, out var link))
        {
            await WaitForCommandAsync(link.DeleteCommand, null, cancellationToken);
            return Ok($"Disconnected {senderSlotId}→{receiverSlotId}.");
        }
        return Error("No connection found between the specified slots.");
    }



    // ────────────────────────── Slot Channel ──────────────────────────

    [Description("Changes the channel type of a slot. Channels: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'. NOT undoable: this is a direct channel write, not a history entry.")]
    private async Task<string> SetSlotChannel(
        [Description("Node index.")] int nodeIndex,
        [Description("Slot index.")] int slotIndex,
        [Description("New channel type.")] string channel,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(nodeIndex, slotIndex, out var slot, out var error)) return error;
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");
        await WaitForCommandAsync(slot.SetChannelCommand, ch, cancellationToken);
        return Ok($"Slot [{nodeIndex}][{slotIndex}] channel → {ch}.");
    }

    [Description("Gets runtime ID of a slot inside SlotEnumerator by condition value")]
    private string GetEnumSlotByValue(
        [Description("Node index")] int nodeIndex,
        [Description("SlotEnumerator property name")] string propertyName,
        [Description("Condition value: enum name or True/False")] string conditionValue)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null || !prop.Value.IsSlotEnumerator)
            return Error($"'{propertyName}' is not SlotEnumerator on node [{nodeIndex}]");

        if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator)
            return Error($"SlotEnumerator '{propertyName}' is null");

        if (enumerator.SelectorType is null)
            return Error($"No SelectorType set. Call SetEnumSlotCollection first");

        // 按标签匹配，而不是把名字解析成枚举值再查表：每个条目自己就带着它的选择器值，
        // 而把它从字符串变回枚举需要 `Enum.Parse(Type, …)` —— 那正是这里要绕开的反射。
        ISlotComponent? slot = null;
        foreach (var item in enumerator.Slots)
        {
            if (item.Value is null) continue;
            if (!string.Equals(item.Value.ToString(), conditionValue, StringComparison.OrdinalIgnoreCase)) continue;

            slot = item.Slot;
            break;
        }

        if (slot is null)
            return Error($"'{conditionValue}' not found in SlotEnumerator");

        return new VeloxJsonObject
        {
            ["ok"] = true,
            ["nodeIndex"] = nodeIndex,
            ["property"] = propertyName,
            ["condition"] = conditionValue,
            ["slotId"] = GetComponentId(slot),
            ["channel"] = slot.Channel.ToString()
        }.ToJson();
    }

    [Description("Sets SlotChannel of slot inside SlotEnumerator by condition value. NOT undoable: this is a direct channel write, not a history entry.")]
    private async Task<string> SetEnumSlotChannel(
        [Description("Node index")] int nodeIndex,
        [Description("SlotEnumerator property")] string propertyName,
        [Description("Condition value")] string conditionValue,
        [Description("New channel")] string channel,
        CancellationToken cancellationToken = default)
    {
        var getResult = GetEnumSlotByValue(nodeIndex, propertyName, conditionValue);
        var parsed = (VeloxJsonObject)VeloxJsonValue.Parse(getResult);
        if ((parsed["ok"] as VeloxJsonScalar)?.AsBoolean() != true) return getResult;

        var slotId = (parsed["slotId"] as VeloxJsonScalar)?.Text;
        if (string.IsNullOrEmpty(slotId)) return Error("No slotId returned");
        if (slotId is null || FindComponentById(slotId) is not ISlotComponent slot) return Error($"Slot '{slotId}' not found");
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'");

        await WaitForCommandAsync(slot.SetChannelCommand, ch, cancellationToken);
        RefreshSlotAnchorsIfEnumSlotNode((INodeComponent)Tree.Nodes[nodeIndex]);
        return Ok($"Slot '{conditionValue}' in {propertyName}[{nodeIndex}] channel set to {ch}");
    }

    [Description("Connects one slot of a sender SlotEnumerator (chosen by 'senderCondition') to a receiver slot. The receiver is either PLAIN — name its property in 'receiverSlot' (e.g. 'InputSlot'), or pass a numeric slot index — or a slot INSIDE another SlotEnumerator, which needs both 'receiverSlot' (that enumerator's property name) and 'receiverCondition' (which of its slots). A condition value is whatever the slots on that side answer to: an enum member name, 'True'/'False' for a bool selector, or the PORT NAME when the enumerator is driven by an ISlotProvider — the Python nodes' 'InputSlots' take e.g. 'stats'. Naming a SlotEnumerator in 'receiverSlot' while leaving 'receiverCondition' out is the common mistake: a SlotEnumerator is not itself a slot, and the refusal will say so.")]
    private async Task<string> ConnectEnumSlot(
        [Description("Sender node index")] int senderNodeIndex,
        [Description("Sender SlotEnumerator property")] string senderProperty,
        [Description("Which of the sender's slots: enum member name, 'True'/'False' for a bool selector, or the port name for an ISlotProvider-driven enumerator.")] string senderCondition,
        [Description("Receiver node index")] int receiverNodeIndex,
        [Description("Receiver slot: a plain slot's property name (e.g. 'InputSlot'), a numeric slot index, or — together with receiverCondition — the property name of the SlotEnumerator the receiver lives in.")] string receiverSlot,
        [Description("Which of the receiver SlotEnumerator's slots: enum member name, 'True'/'False' for a bool selector, or the port name for an ISlotProvider-driven enumerator. Required whenever 'receiverSlot' names a SlotEnumerator.")] string? receiverCondition = null,
        CancellationToken cancellationToken = default)
    {
        var senderResult = GetEnumSlotByValue(senderNodeIndex, senderProperty, senderCondition);
        var senderParsed = (VeloxJsonObject)VeloxJsonValue.Parse(senderResult);
        if ((senderParsed["ok"] as VeloxJsonScalar)?.AsBoolean() != true) return senderResult;

        var senderSlotId = (senderParsed["slotId"] as VeloxJsonScalar)?.Text;
        if (string.IsNullOrEmpty(senderSlotId)) return Error("No sender slotId");
        if (senderSlotId is null || FindComponentById(senderSlotId) is not ISlotComponent sender) return Error($"Sender '{senderSlotId}' not found");

        if (!TryGetNode(receiverNodeIndex, out var receiverNode, out var error)) return error;
        ISlotComponent? receiver;

        if (!string.IsNullOrEmpty(receiverCondition))
        {
            // Receiver is also a SlotEnumerator slot — resolve by condition value.
            var receiverResult = GetEnumSlotByValue(receiverNodeIndex, receiverSlot, receiverCondition!);
            var receiverParsed = (VeloxJsonObject)VeloxJsonValue.Parse(receiverResult);
            if ((receiverParsed["ok"] as VeloxJsonScalar)?.AsBoolean() != true) return receiverResult;
            var receiverSlotId = (receiverParsed["slotId"] as VeloxJsonScalar)?.Text;
            if (string.IsNullOrEmpty(receiverSlotId)) return Error("No receiver slotId");
            if (receiverSlotId is null || FindComponentById(receiverSlotId) is not ISlotComponent enumReceiver)
                return Error($"Receiver '{receiverSlotId}' not found");
            receiver = enumReceiver;
        }
        else if (int.TryParse(receiverSlot, out var receiverIndex))
        {
            if (!TryGetSlot(receiverNodeIndex, receiverIndex, out receiver, out error)) return error;
        }
        else
        {
            var prop = FindProperty(receiverNode!, receiverSlot);
            if (prop is null || !prop.Value.HoldsASingleSlot(receiverNode!))
                return Error(prop is not null && prop.Value.IsSlotEnumerator
                    ? $"'{receiverSlot}' is a SlotEnumerator on node [{receiverNodeIndex}] — pick one of its slots by passing receiverCondition (the port or member name), not the property itself."
                    : $"'{receiverSlot}' not a slot on node [{receiverNodeIndex}]");
            receiver = prop.Value.Get(receiverNode!) as ISlotComponent;
            if (receiver == null) return Error($"Slot '{receiverSlot}' is null");
        }

        if (receiver is null) return Error($"Receiver '{receiverSlot}' could not be resolved");
        await SendReceiveAsync(sender, receiver, cancellationToken);

        bool connected = receiver is not null && VerifyConnection(sender, receiver);
        var senderLabel = $"[{senderNodeIndex}].{senderProperty}[{senderCondition}]";
        var receiverLabel = $"[{receiverNodeIndex}].{receiverSlot}";
        if (!connected && receiver is not null)
            return ConnectionRejected(sender, receiver, senderLabel, receiverLabel);
        return Ok($"Connected {senderLabel} to {receiverLabel}");
    }

    // ────────────────────────── Link Inspection ──────────────────────────
    
    [Description("Gets full detail of a link by runtime ID: sender/receiver slots, parent nodes, properties.")]
    private string GetLinkDetail(
        [Description("Runtime ID of the link.")] string linkId)
    {
        if (FindComponentById(linkId) is not ILinkComponent component) return Error($"Link '{linkId}' not found.");

        var obj = new VeloxJsonObject
        {
            ["id"] = linkId,
            ["visible"] = component.IsVisible,
        };

        if (component.Sender != null)
        {
            obj["sender"] = new VeloxJsonObject
            {
                ["slotId"] = GetComponentId(component.Sender),
                ["nodeId"] = component.Sender.Parent != null ? GetComponentId(component.Sender.Parent) : null,
                ["nodeIndex"] = component.Sender.Parent != null ? IndexOfNode(component.Sender.Parent) : -1,
            };
        }
        if (component.Receiver != null)
        {
            obj["receiver"] = new VeloxJsonObject
            {
                ["slotId"] = GetComponentId(component.Receiver),
                ["nodeId"] = component.Receiver.Parent != null ? GetComponentId(component.Receiver.Parent) : null,
                ["nodeIndex"] = component.Receiver.Parent != null ? IndexOfNode(component.Receiver.Parent) : -1,
            };
        }

        AppendScalarProperties(obj, component);
        return obj.ToJson();
    }
}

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
    [Description("Moves a node by relative offset. Coordinate system: +offsetX = rightward, +offsetY = downward (origin is top-left). Mirrors GUI node-drag exactly: dispatches MoveCommand with an Offset delta, so the delta is applied in view space and scaled to world, and the node's z-order (Anchor.Layer) is preserved. NOT undoable (Core's move has no undo entry).")]
    private async Task<string> MoveNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Horizontal offset px.")] double offsetX,
        [Description("Vertical offset px.")] double offsetY,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var n = node;
        // MoveCommand, not SetAnchorCommand: `node.Anchor`'s getter returns the value *collapsed* by the
        // canvas Scale, so reading it and writing the sum back as an absolute anchor lands the node at
        // roughly half the intended distance whenever the user is zoomed out — which is exactly when an
        // agent is arranging a large graph. MoveCommand is the path a drag takes, so the offset is
        // interpreted as view-space and converted with the live scale.
        await WaitForCommandAsync(n.MoveCommand, new Offset(offsetX, offsetY), cancellationToken);
        RefreshSlotAnchors(n);
        return Ok($"Moved {nodeIndex} by ({offsetX},{offsetY}).");
    }

    [Description("Sets absolute position of a node. Coordinate system: origin (0,0) is top-left; left (X) increases rightward, top (Y) increases downward. Mirrors GUI node placement: dispatches SetAnchorCommand, which is NOT undoable (Core's move command has no undo entry). Z-order is left alone unless you pass layer.")]
    private async Task<string> SetNodePosition(
        [Description("Node index.")] int nodeIndex,
        [Description("Left px.")] double left,
        [Description("Top px.")] double top,
        [Description("Layer (z-order). Omit to keep the node's current layer — passing a value replaces it.")] int? layer = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var n = node;
        // An omitted layer keeps the current one. Defaulting it to 0 would silently drop every positioned
        // node to the bottom of the z-order, which reads as a rendering bug rather than a tool result.
        // Safe to read: Anchor.Collapse keeps Layer, only Horizontal/Vertical are scale-dependent.
        var effectiveLayer = layer ?? n.Anchor.Layer;
        await WaitForCommandAsync(n.SetAnchorCommand, new Anchor(left, top, effectiveLayer), cancellationToken);
        RefreshSlotAnchors(n);
        return Ok($"Position {nodeIndex} → ({left},{top},{effectiveLayer}).");
    }

    [Description("Resizes a node. Dispatches SetSizeCommand, which is NOT undoable (mirrors Core's resize semantics).")]
    private async Task<string> ResizeNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Width px.")] double width,
        [Description("Height px.")] double height,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var n = node;
        var oldWorld = n.GetWorldSize();
        var oldSize = new Size(oldWorld.Width, oldWorld.Height);
        var newSize = new Size(width, height);
        if (oldSize.Width == newSize.Width && oldSize.Height == newSize.Height)
            return Ok($"Resized {nodeIndex} → ({width},{height}).");
        await WaitForCommandAsync(n.SetSizeCommand, newSize, cancellationToken);
        RefreshSlotAnchors(n);
        return Ok($"Resized {nodeIndex} → ({width},{height}).");
    }

    [Description("Deletes a node. Cascade: auto-deletes all child slots and their connections — no need to delete them first.")]
    private async Task<string> DeleteNode(
        [Description("Node index.")] int nodeIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        await WaitForCommandAsync(node.DeleteCommand, null, cancellationToken);
        return Ok($"Node {nodeIndex} deleted.");
    }

    [Description("Deletes a slot and its connections.")]
    private async Task<string> DeleteSlot(
        [Description("Node index.")] int nodeIndex,
        [Description("Slot index within the node.")] int slotIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(nodeIndex, slotIndex, out var slot, out var error)) return error;
        await WaitForCommandAsync(slot.DeleteCommand, null, cancellationToken);
        return Ok($"Slot [{nodeIndex}][{slotIndex}] deleted.");
    }

    [Description("Connects slots by node and slot index. Indices shift on SlotEnumerator nodes — use only after ListSlotProperties confirms a stable index. Returns the sender/receiver property names so you can switch to property routing.")]
    private async Task<string> ConnectSlots(
        [Description("Sender node index.")] int senderNodeIndex,
        [Description("Sender slot index.")] int senderSlotIndex,
        [Description("Receiver node index.")] int receiverNodeIndex,
        [Description("Receiver slot index.")] int receiverSlotIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(senderNodeIndex, senderSlotIndex, out var senderSlot, out var error)) return error;
        if (!TryGetSlot(receiverNodeIndex, receiverSlotIndex, out var receiverSlot, out error)) return error;

        // Preflight: resolve property names so failure diagnostics are actionable
        var senderPropMap = BuildSlotPropertyMap(Tree.Nodes[senderNodeIndex]);
        var receiverPropMap = BuildSlotPropertyMap(Tree.Nodes[receiverNodeIndex]);
        senderPropMap.TryGetValue(senderSlot!, out var senderPropHint);
        receiverPropMap.TryGetValue(receiverSlot!, out var receiverPropHint);

        await SendReceiveAsync(senderSlot!, receiverSlot!, cancellationToken);

        bool connected = VerifyConnection(senderSlot!, receiverSlot!);
        if (!connected)
        {
            var details = new Dictionary<string, object?>
            {
                ["preferredAlternative"] = $"ConnectByProperty senderNode={senderNodeIndex} senderProperty={senderPropHint ?? "?"} receiverNode={receiverNodeIndex} receiverProperty={receiverPropHint ?? "?"}",
            };
            if (senderPropHint != null) details["senderProperty"] = senderPropHint;
            if (receiverPropHint != null) details["receiverProperty"] = receiverPropHint;
            return ConnectionRejected(senderSlot!, receiverSlot!,
                $"[{senderNodeIndex}][{senderSlotIndex}]", $"[{receiverNodeIndex}][{receiverSlotIndex}]", details);
        }

        var result = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["message"] = $"Connected [{senderNodeIndex}][{senderSlotIndex}]→[{receiverNodeIndex}][{receiverSlotIndex}].",
        };
        if (senderPropHint != null) result["senderProperty"] = senderPropHint;
        if (receiverPropHint != null) result["receiverProperty"] = receiverPropHint;
        if (senderPropHint != null && receiverPropHint != null)
            result["preferPropertyRoute"] = $"Next time use ConnectByProperty senderNode={senderNodeIndex} senderProperty={senderPropHint} receiverNode={receiverNodeIndex} receiverProperty={receiverPropHint}";
        return result.ToJson();
    }

    [Description("Connects two slots by their runtime IDs. IDs are stable across UI redraws but NOT across SlotEnumerator reconfiguration — use only with IDs obtained after the latest collection configuration. The framework may silently reject: a rejected connection fails with code `connection_rejected` and `details.reasons` / `details.hint`.")]
    private async Task<string> ConnectSlotsById(
        [Description("Runtime ID of the sender slot.")] string senderSlotId,
        [Description("Runtime ID of the receiver slot.")] string receiverSlotId,
        CancellationToken cancellationToken = default)
    {
        if (FindComponentById(senderSlotId) is not ISlotComponent sender) return Error($"Sender slot '{senderSlotId}' not found.");
        if (FindComponentById(receiverSlotId) is not ISlotComponent receiver) return Error($"Receiver slot '{receiverSlotId}' not found.");

        // Preflight: resolve property names for richer diagnostics
        var senderPropHint = sender.Parent != null ? (BuildSlotPropertyMap(sender.Parent).TryGetValue(sender, out var sp) ? sp : null) : null;
        var receiverPropHint = receiver.Parent != null ? (BuildSlotPropertyMap(receiver.Parent).TryGetValue(receiver, out var rp) ? rp : null) : null;

        await SendReceiveAsync(sender, receiver, cancellationToken);

        bool connected = VerifyConnection(sender, receiver);
        if (!connected)
        {
            var details = new Dictionary<string, object?>();
            if (senderPropHint != null) details["senderProperty"] = senderPropHint;
            if (receiverPropHint != null) details["receiverProperty"] = receiverPropHint;
            return ConnectionRejected(sender, receiver, senderSlotId, receiverSlotId,
                details.Count > 0 ? details : null);
        }

        var result = new VeloxJsonObject { ["status"] = "ok", ["message"] = $"Connected {senderSlotId}→{receiverSlotId}." };
        if (senderPropHint != null) result["senderProperty"] = senderPropHint;
        if (receiverPropHint != null) result["receiverProperty"] = receiverPropHint;
        return result.ToJson();
    }

    [Description("Removes a connection between two slots by node/slot indices.")]
    private async Task<string> DisconnectSlots(
        [Description("Sender node index.")] int senderNodeIndex,
        [Description("Sender slot index.")] int senderSlotIndex,
        [Description("Receiver node index.")] int receiverNodeIndex,
        [Description("Receiver slot index.")] int receiverSlotIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(senderNodeIndex, senderSlotIndex, out var senderSlot, out var error)) return error;
        if (!TryGetSlot(receiverNodeIndex, receiverSlotIndex, out var receiverSlot, out error)) return error;

        if (Tree.LinksMap.TryGetValue(senderSlot!, out var dic) && dic.TryGetValue(receiverSlot!, out var link))
        {
            await WaitForCommandAsync(link.DeleteCommand, null, cancellationToken);
            return Ok($"Disconnected [{senderNodeIndex}][{senderSlotIndex}]✕[{receiverNodeIndex}][{receiverSlotIndex}].");
        }
        return Error("No connection found between the specified slots.");
    }

    [Description("Executes ReceiveCommand on a node and waits for completion. Returns an error if the receive fails or exceeds timeoutMs. Requires host node-execution enablement.")]
    private async Task<string> ExecuteNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter (becomes the node's single input arrival, nullable).")] string? parameter = null,
        [Description("Optional timeout in milliseconds. Omit to wait indefinitely (the tool call's own cancellation still applies).")] int? timeoutMs = null,
        [Description("How to interpret 'parameter': auto (default) parses valid JSON into a structured object/array/scalar and keeps non-JSON as a string; json requires valid JSON and rejects invalid text; text always passes the raw string.")] string parameterMode = "auto",
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("ExecuteNode is disabled by host policy. The host must enable node execution via SetAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        if (!TryResolveNodeParameter(parameter, parameterMode, out var nodeInput, out var parameterError))
            return Error(parameterError);
        try
        {
            await WaitForCommandAsync(node.ReceiveCommand,
                new TaskContext(NodeInput.Single(new InputArrival(value: nodeInput))), cancellationToken, timeoutMs);
            return Ok($"Receive on node {nodeIndex} completed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Error($"Receive on node {nodeIndex} was cancelled.");
        }
        catch (Exception ex)
        {
            return Error($"Receive on node {nodeIndex} failed: {ex.Message}");
        }
    }

    [Description("Executes BroadcastCommand on a node and waits for completion; downstream dispatch is fire-and-forget. Requires host node-execution enablement.")]
    private async Task<string> BroadcastNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter.")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("BroadcastNode is disabled by host policy. The host must enable node execution via SetAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        try
        {
            await WaitForCommandAsync(node.BroadcastCommand, parameter, cancellationToken, timeoutMs);
            return Ok($"Broadcast on node {nodeIndex} completed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Broadcast on node {nodeIndex} failed: {ex.Message}");
        }
    }

    [Description("Undoes the last action.")]
    private async Task<string> Undo(CancellationToken cancellationToken = default)
    {
        await WaitForCommandAsync(Tree.UndoCommand, null, cancellationToken);
        return Ok("Undo.");
    }

    [Description("Redoes the last undone action.")]
    private async Task<string> Redo(CancellationToken cancellationToken = default)
    {
        await WaitForCommandAsync(Tree.RedoCommand, null, cancellationToken);
        return Ok("Redo.");
    }

    /// <summary>
    /// Clears the entire undo/redo history. The canvas state is left untouched — only the
    /// recorded mutation trail is dropped. Use after a batch op the user must not undo through
    /// (e.g. ClearCanvas), so the user cannot walk back past the boundary.
    /// </summary>
    [Description("Clears the entire undo/redo history WITHOUT touching the canvas. The workflow state stays as-is; only the recorded mutation trail is dropped. Use after a bulk operation (e.g. clearing the canvas) so undo cannot walk back past the boundary.")]
    private string ClearHistory()
    {
        Tree.GetHelper().ClearHistory();
        return Ok("Undo/redo history cleared (canvas untouched).");
    }
}

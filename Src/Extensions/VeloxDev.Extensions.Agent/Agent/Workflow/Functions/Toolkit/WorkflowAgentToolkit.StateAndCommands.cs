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
    // ────────────────────────── State Tracking / Diff Functions ──────────────────────────

    [Description("Returns a compact, versioned snapshot of the whole graph, or only what changed since the version you pass. First call (or any stale/missing sinceVersion) returns a full snapshot: nodeCols + nodes rows and linkCols + links rows, keyed by RuntimeId. Pass the returned version as sinceVersion to get only addedNodes/removedNodes/modifiedNodes and addedLinks/removedLinks. Property values longer than maxValueChars appear as {length,hash,readWith} instead of their text, so a large script is never dumped; read one back with ReadComponentProperty using its node id and property name. Prefer this over ListNodes + ListConnections when you need a state refresh. If your context was compacted and you no longer hold the previous snapshot, omit sinceVersion — a version alone cannot prove you still have the baseline. Pass maxNodes/nodeOffset to page the node rows (links are kept only when both endpoints are in the returned page). Set skeleton=true for a topology-only list of [id,type] rows and [id,sender,receiver] links. A paged or skeleton reply has resumable:false and no version: only an unpaged full reply can establish a baseline for a later delta.")]
    private string GetWorkflowState(
        [Description("The version a previous GetWorkflowState reply returned. Omit (or pass a stale value) for a full snapshot.")] long? sinceVersion = null,
        [Description("Longest property value to inline. Longer values become {length,hash,readWith}. 0 = no cap.")] int maxValueChars = 256,
        [Description("true = compact JSON (default); false = indented JSON.")] bool compact = true,
        [Description("Maximum node rows to return from nodeOffset. 0 = all remaining. Paging makes the reply non-resumable (no version).")] int maxNodes = 0,
        [Description("Zero-based node row to start from. Must be 0 or greater. Paging makes the reply non-resumable (no version).")] int nodeOffset = 0,
        [Description("true = cheap topology only: node rows are [id,type] and links are [id,sender,receiver], with no geometry, slots or properties. Not a baseline for a delta.")] bool skeleton = false)
    {
        return _tracker.GetWorkflowState(sinceVersion, maxValueChars, compact, maxNodes, nodeOffset, skeleton);
    }

    [Description("Marks the workflow tree as dirty so the view refreshes consistently. When the host has not enabled automatic dirty marking, call it exactly once at the end of a mutation task; when it has, the framework already does it.")]
    private string MarkDirty()
    {
        Tree.GetHelper().MarkDirty();
        return Ok("Tree marked dirty.");
    }

    // ────────────────────────── Generic Command Execution ──────────────────────────

    [Description("Executes any command on a node by index. Use ListComponentCommands to discover available commands. Disabled by default: the host must allowlist the command via WithAllowedGenericCommands.")]
    private async Task<string> ExecuteCommandOnNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Command name, e.g. 'ReceiveCommand'. 'Command' suffix optional.")] string commandName,
        [Description("JSON parameter, or null.")] string? jsonParameter = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.IsGenericCommandAllowed(commandName))
            return Error($"Generic command execution is disabled by host policy. The host must allowlist '{commandName}' via WithAllowedGenericCommands.");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var result = await AgentCommandExecutor.ExecuteAsync(node, commandName, jsonParameter, cancellationToken);
        RefreshSlotAnchorsIfEnumSlotNode(node);
        return Ok($"Command '{result.CommandName}' executed.");
    }

    [Description("Executes any command on a component by runtime ID. Works for nodes, slots, links. Disabled by default: the host must allowlist the command via WithAllowedGenericCommands.")]
    private async Task<string> ExecuteCommandById(
        [Description("Runtime ID.")] string runtimeId,
        [Description("Command name.")] string commandName,
        [Description("JSON parameter, or null.")] string? jsonParameter = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.IsGenericCommandAllowed(commandName))
            return Error($"Generic command execution is disabled by host policy. The host must allowlist '{commandName}' via WithAllowedGenericCommands.");
        var component = FindComponentById(runtimeId);
        if (component == null)
            return Error($"Component '{runtimeId}' not found.");
        var result = await AgentCommandExecutor.ExecuteAsync(component, commandName, jsonParameter, cancellationToken);
        if (component is INodeComponent cmdNode)
            RefreshSlotAnchorsIfEnumSlotNode(cmdNode);
        return Ok($"Command '{result.CommandName}' executed.");
    }

    [Description("Creates a node (via CreateNodeCommand — never modify the Nodes collection directly). Width/height: 0 reads the type's default ([DefaultSize]) if declared, else 300×260. Position auto-offsets to avoid overlap. A node whose ports are selector-driven is created with NO ports — its slots exist only once a selector has been set — so configure them with SetEnumSlotCollection before connecting anything to it. ListSlotProperties reporting count:0 on a SlotEnumerator property means exactly that, not that the property is missing.")]
    private async Task<string> CreateNode(
        [Description("Fully-qualified type name.")] string fullTypeName,
        [Description("Left px. Consider existing node positions to avoid overlap.")] double left = 0,
        [Description("Top px. Consider existing node positions to avoid overlap.")] double top = 0,
        [Description("Width px. 0 = type's default size (fallback 300×260). Use GetComponentContext to discover the exact default.")] double width = 0,
        [Description("Height px. 0 = type's default size (fallback 300×260). Use GetComponentContext to discover the exact default.")] double height = 0,
        CancellationToken cancellationToken = default)
    {
        var type = TypeIntrospector.ResolveType(fullTypeName);
        if (type == null)
            return Error($"Type '{fullTypeName}' not found.");
        if (!typeof(INodeComponent).IsAssignableFrom(type))
            return Error($"'{fullTypeName}' does not implement INodeComponent.");

        var nodeAccessor = AIContextTreeRegistry.FindAccessor(type.FullName ?? type.Name);
        if (nodeAccessor is null) return Error($"Type '{fullTypeName}' is not in the agent context tree.");
        if (!nodeAccessor.HasPublicParameterlessConstructor)
            return Error($"'{fullTypeName}' cannot be created with no arguments.");

        // Resolve a non-zero size: the caller's explicit value wins; otherwise read the node's real
        // default baked into the field initializer by the generator ([DefaultSize]), which survives
        // construction. Only fall back to the deterministic 300×260 if the type declares no default at all.
        INodeComponent node;
        try
        {
            node = (INodeComponent)nodeAccessor.Create();
            if (width <= 0) width = node.Size.Width > 0 ? node.Size.Width : 300;
            if (height <= 0) height = node.Size.Height > 0 ? node.Size.Height : 260;
        }
        catch (Exception ex)
        {
            return Error($"Failed to create node: {ex.Message}");
        }

        // Auto-offset to avoid overlapping existing nodes using spatial query. The query runs in the
        // collapsed frame (QueryNodes reads Anchor's getter frame), while the caller's left/top/width/height
        // are world coordinates; convert the rectangle once instead of comparing the two frames.
        const double padding = 30;
        var scale = Tree.Layout?.Scale;
        bool moved = false;
        try
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                // Query only nodes that intersect with the candidate region (padded)
                var viewTopLeft = new Anchor(left - padding, top - padding, 0).Collapse(scale);
                var viewSize = new Size(width + padding * 2, height + padding * 2).Collapse(scale);
                var queryViewport = new Viewport(
                    viewTopLeft.Horizontal, viewTopLeft.Vertical,
                    viewSize.Width, viewSize.Height);
                var nearby = Tree.QueryNodes(queryViewport);

                bool overlap = false;
                foreach (var existing in nearby)
                {
                    var existingAnchor = existing.GetWorldAnchor();
                    var existingSize = existing.GetWorldSize();
                    double ex = existingAnchor.Horizontal;
                    double ew = existingSize.Width;

                    // Shift right of the overlapping node
                    left = ex + ew + padding;
                    moved = true;
                    overlap = true;
                    break;
                }
                if (!overlap) break;
            }
        }
        catch
        {
            // Spatial map not enabled — fall back to linear scan, in the same world frame.
            for (int attempt = 0; attempt < 100; attempt++)
            {
                bool overlap = false;
                foreach (var existing in Tree.Nodes)
                {
                    var existingAnchor = existing.GetWorldAnchor();
                    var existingSize = existing.GetWorldSize();
                    double ex = existingAnchor.Horizontal;
                    double ey = existingAnchor.Vertical;
                    double ew = existingSize.Width;
                    double eh = existingSize.Height;

                    if (left < ex + ew + padding && left + width + padding > ex &&
                        top < ey + eh + padding && top + height + padding > ey)
                    {
                        overlap = true;
                        left = ex + ew + padding;
                        moved = true;
                        break;
                    }
                }
                if (!overlap) break;
            }
        }

        try
        {
            node.Anchor = new Anchor(left, top, 0);
            // Set size before adding to tree so the first Virtualize call (fired by
            // OnNodesChanged → Nodes.Add) already sees the correct bounds.  If size
            // were set afterwards the node would enter the spatial index with zero-size
            // bounds and miss the viewport check, causing it to never enter VisibleItems.
            node.Size = new Size(width, height);
            await WaitForCommandAsync(Tree.CreateNodeCommand, node, cancellationToken);
            var result = new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(node),
                ["i"] = IndexOfNode(node),
                ["x"] = left,
                ["y"] = top,
                ["w"] = width,
                ["h"] = height,
            };
            if (moved)
                result["repositioned"] = true;
            return result.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Failed to create node: {ex.Message}");
        }
    }

    [Description("Creates a dynamic slot on a node via CreateSlotCommand. Only use when the node does NOT already define typed slot properties (e.g. InputSlot/OutputSlot) — those are auto-created by source generator.")]
    private async Task<string> CreateSlotOnNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Fully-qualified slot type name.")] string fullSlotTypeName,
        [Description("Channel: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'.")] string channel = "OneBoth",
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");

        var type = TypeIntrospector.ResolveType(fullSlotTypeName);
        if (type == null)
            return Error($"Type '{fullSlotTypeName}' not found.");
        if (!typeof(ISlotComponent).IsAssignableFrom(type))
            return Error($"'{fullSlotTypeName}' does not implement ISlotComponent.");

        var slotAccessor = AIContextTreeRegistry.FindAccessor(type.FullName ?? type.Name);
        if (slotAccessor is null) return Error($"Type '{fullSlotTypeName}' is not in the agent context tree.");
        if (!slotAccessor.HasPublicParameterlessConstructor)
            return Error($"'{fullSlotTypeName}' cannot be created with no arguments.");

        try
        {
            var slot = (ISlotComponent)slotAccessor.Create();
            slot.Channel = ch;
            await WaitForCommandAsync(node.CreateSlotCommand, slot, cancellationToken);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(slot),
                ["si"] = node.Slots.IndexOf(slot),
            }.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Failed to create slot: {ex.Message}");
        }
    }
}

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
    // ────────────────────────── Interaction Tools ──────────────────────────

    [Description("Presents a selection to the user and waits for their answer. Supports single-choice (default) and multi-choice mode. A free-text input field is always shown below the options so the user can type a custom response. Returns a JSON object with status, and depending on mode: 'chosen' (single) or 'chosenList' (multi), plus 'freeText'.")]
    private async Task<string> RequestSelection(
        [Description("A clear, concise prompt describing what the user needs to choose.")] string prompt,
        [Description("JSON array of option strings the user can pick from, e.g. [\"Option A\",\"Option B\"].")] string optionsJson,
        [Description("Label shown above the free-text input field. Provide this in the user's configured output language.")] string freeTextPrompt,
        [Description("When true, the user may select MULTIPLE options (checkboxes). When false (default), the user selects exactly one option (radio-buttons).")] bool allowMultiSelect = false)
    {
        string[] options;
        try { options = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(optionsJson)).Select(t => ((VeloxJsonScalar)t).AsString()!)]; }
        catch (Exception ex) { return Error($"Invalid options JSON: {ex.Message}"); }

        if (options.Length == 0) return Error("No options provided.");
        var handler = _scope.EffectiveSelectionHandler;
        if (handler is null) return Error("No SelectionHandler registered on WorkflowAgentScope.");

        var result = await handler(prompt, options, freeTextPrompt, allowMultiSelect);
        if (result == null)
            return Error("User rejected the selection.");

        if (allowMultiSelect)
        {
            var selected = result.SelectedOptions?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];
            var freeText = result.FreeTextResponse;
            return new VeloxJsonObject
            {
                ["status"] = selected.Count > 0 || !string.IsNullOrWhiteSpace(freeText) ? "ok" : "cancelled",
                ["chosenList"] = VeloxJsonValue.From(selected),
                ["freeText"] = freeText,
            }.ToJson();
        }
        else
        {
            var chosen = result.SelectedOption;
            if (chosen == null && string.IsNullOrWhiteSpace(result.FreeTextResponse))
                return Error("User rejected the selection.");

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["chosen"] = chosen ?? result.FreeTextResponse,
                ["freeText"] = result.FreeTextResponse,
            }.ToJson();
        }
    }

    [Description("Requests explicit user confirmation before performing a dangerous or sensitive operation (e.g. deleting nodes, bulk mutations). The user can allow once, allow always for this session, or deny. Do NOT proceed with the operation if this tool returns denied.")]
    private async Task<string> RequestConfirmation(
        [Description("A stable, unique key identifying this operation type, e.g. 'delete-all-nodes'. Used to remember session-wide approvals.")] string operationKey,
        [Description("A human-readable description of what will happen if confirmed.")] string description)
    {
        if (!_scope.HasConfirmationHandler) return Error("No ConfirmationHandler registered on WorkflowAgentScope.");

        // 与权限闸门的 key 命名空间隔离：模型选的 key 不能预批准某个工具或模式切换。
        var allowed = await _scope.ResolveRequestConfirmationAsync(operationKey, description);
        if (!allowed)
            return new VeloxJsonObject { ["status"] = "denied", ["message"] = "User denied the operation. Do NOT proceed." }.ToJson();

        return new VeloxJsonObject { ["status"] = "ok", ["message"] = "User confirmed. Proceed." }.ToJson();
    }
}

using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope
{
    // ── 能力包络：骨架之后每轮补的那一块 ──────────────────────────────────────
    //
    // 骨架（ProvideProgressiveContextPrompt）是「调用那一刻的快照」，宿主把它冻进 ChatOptions.Instructions
    // 之后就不再变。而本 scope 的 Version 会在二十多处配置变更时自增，那些变更全都只喂给那个冻住的字符串。
    // 于是模型会拿着过期的自我描述工作：宿主在 agent 造好之后调 SetPermissionMode(...)，模型仍按旧挡位行事。
    //
    // 这一块补的就是那个差。它只讲「现在能做什么」，不讲框架是什么（骨架的事）、也不讲图长什么样
    // （ListNodes 渐进披露的事）。它必须由一个专用廉价渲染器产出 —— 骨架一次分配 870 KB，是框架每轮
    // 基线的十九倍，任何情况下都不能每轮跑。

    private readonly StringBuilder _envelopeScratch = new();
    private readonly object _envelopeGate = new();
    private long _envelopeKey = -1;
    private string? _envelope;

    /// <summary>
    /// What the skeleton was rendered from, or <c>null</c> until a skeleton is built. The envelope repairs
    /// only what has drifted since, which is what keeps a section from being said twice: the skeleton
    /// already carries the safety policy, the registered-type catalogue and the custom-tool guidance, and
    /// repeating any of them verbatim costs tokens and attention without adding a fact.
    /// </summary>
    private SkeletonReceipt? _skeletonReceipt;


    /// <summary>
    /// Records what the prompt just built carried, so the envelope can tell what has drifted.
    /// <para>
    /// This assumes the string this call returned is the one the model is given — which is how both callers
    /// are documented to be used (<c>ChatOptions.Instructions</c>). Rendering a skeleton for any other
    /// purpose (a preview pane, a log, a different agent) makes the envelope treat it as already delivered
    /// and stay quiet about the sections it contained. Attach the skeleton to the agent you are describing,
    /// or accept the envelope will consider its content stated.
    /// </para>
    /// </summary>
    private void CaptureSkeletonReceipt()
    {
        _skeletonReceipt = new SkeletonReceipt
        {
            PermissionMode = _permission.Mode,
            PermissionRevision = PermissionRevision,
            SafetyOverrideLength = OverrideLengthFor(_permission.Mode),
            OutputLanguage = _outputLanguage.HasValue ? (int)_outputLanguage.Value : -1,
            CustomToolPromptLength = _customToolPrompt.Length,
            Enums = CollectTypeNames(CustomerEnums),
            Interfaces = CollectTypeNames(CustomerInterfaces),
            Components = CollectTypeNames(CustomerComponents),
            Data = CollectTypeNames(CustomerData),
        };
    }

    private static HashSet<string> CollectTypeNames(Dictionary<AgentLanguages, HashSet<Type>> source)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in source.Values)
            foreach (var t in set)
                names.Add(t.FullName ?? t.Name);
        return names;
    }

    private int OverrideLengthFor(AgentPermissionMode mode)
        => _modePromptOverrides.TryGetValue(mode, out var body) ? (body?.Length ?? 0) : -1;

    // 每轮渲染的缓存键：Version、预算档位与当前树的选中集 revision。
    // 档位与选中集都会在 Version 不变时移动 —— 选中集是宿主输入，不是 scope 配置。
    // revision 刻意不进 Version：那会连带让 BuildDynamicTools 重建全部工具包装。
    // 三段位不重叠（版本与 revision 各 24 位、档位 3 位），现实运行中不会碰撞。
    internal long ContextKey
    {
        get
        {
            var version = Version & 0xFFFFFFL;
            var revision = WorkflowAgentSelection.RevisionFor(Tree) & 0xFFFFFFL;
            var band = (long)(UsageBand() & 0x7);

            return unchecked((version << 32) | (revision << 8) | band);
        }
    }

    /// <summary>
    /// How close this run is to any of its call budgets, as 0–5: 0 while there is headroom, 4 once past 80%
    /// of a cap, 5 once a cap is spent. Bands rather than raw counts because a raw count changes on every
    /// tool call, which would make the rendered text differ every turn and put a string on the per-turn
    /// path for no new information — a warning is worth acting on, a counter ticking up is not.
    /// </summary>
    private int UsageBand()
    {
        var (toolCalls, readCalls, writeCalls) = CreateToolkit().CallUsage;
        return Math.Max(
            Math.Max(BandFor(toolCalls, MaxToolCalls),
                Math.Max(BandFor(readCalls, MaxReadToolCalls), BandFor(writeCalls, MaxWriteToolCalls))),
            BandFor(TotalTokens, MaxTokens));
    }

    /// <summary>0–5 for one budget: 0 with headroom, 4 past 80% of the cap, 5 once the cap is spent.</summary>
    private static int BandFor(int used, int? cap) => BandFor((long)used, cap);

    /// <summary>0–5 for a long-valued budget.</summary>
    private static int BandFor(long used, int? cap)
    {
        if (!cap.HasValue || cap.Value <= 0) return 0;
        var percent = (int)Math.Min(100L, used * 100 / cap.Value);
        return Math.Min(5, percent / 20);
    }

    /// <summary>
    /// The prompt text this scope contributes on every invocation — the capability envelope.
    /// <para>
    /// Not the skeleton: that belongs to the host, in <c>ChatOptions.Instructions</c>, built once. This is
    /// only the part of the model's self-description that can change while it is running.
    /// </para>
    /// </summary>
    internal string? BuildDynamicInstructions()
    {
        var key = ContextKey;
        if (_envelopeKey == key) return _envelope;

        lock (_envelopeGate)
        {
            if (_envelopeKey != key)
            {
                _envelope = RenderEnvelope();
                _envelopeKey = key;
            }
            return _envelope;
        }
    }

    private string RenderEnvelope()
    {
        var sb = _envelopeScratch;
        sb.Clear();

        sb.AppendLine("## Current Capability State (rendered live, every turn)");
        sb.AppendLine();
        sb.AppendLine("> The prompt above was a snapshot taken at startup. Below is how things stand **now**; where the two disagree, this section wins.");
        sb.AppendLine();

        AppendAgentSelection(sb);
        AppendGates(sb);
        AppendToolSwitches(sb);
        AppendBudgets(sb);

        var receipt = _skeletonReceipt;
        if (receipt is null)
        {
            // No skeleton was ever built, so nothing above has stated any of this and there is nothing to
            // supersede — every section is emitted plainly.
            AppendInteractionSafetyPolicy(sb, supersedes: false);
            AppendOutputLanguageDirective(sb, supersedes: false);
            AppendCustomToolGuidance(sb, fromLength: 0);
            AppendRegisteredTypeDelta(sb, new SkeletonReceipt());
        }
        else
        {
            if (receipt.PermissionMode != _permission.Mode
                || receipt.PermissionRevision != PermissionRevision
                || receipt.SafetyOverrideLength != OverrideLengthFor(_permission.Mode))
                AppendInteractionSafetyPolicy(sb, supersedes: true);

            var outputLanguage = _outputLanguage.HasValue ? (int)_outputLanguage.Value : -1;
            if (receipt.OutputLanguage != outputLanguage)
                AppendOutputLanguageDirective(sb, supersedes: receipt.OutputLanguage >= 0);

            if (receipt.CustomToolPromptLength != _customToolPrompt.Length)
                AppendCustomToolGuidance(sb, fromLength: receipt.CustomToolPromptLength);

            AppendRegisteredTypeDelta(sb, receipt);
        }

        var text = sb.ToString();
        sb.Clear(); // Hand the buffer back empty; this instance is reused on the next render.
        return text;
    }

    private void AppendAgentSelection(StringBuilder sb)
    {
        var rendered = WorkflowAgentSelection.Render(Tree);
        if (rendered.Length == 0) return;

        sb.Append(rendered);
    }

    private void AppendGates(StringBuilder sb)
    {
        sb.AppendLine("### Gates in force");
        sb.AppendLine();
        sb.AppendLine($"- Running node business code (`ExecuteNode` / `ExecuteNodes` / `BroadcastNode` / `ReverseBroadcastNode`): **{(AllowNodeExecution ? "ALLOWED" : "DENIED")}**");

        sb.AppendLine("- Automatic dirty marking: **ON (unconditional) — the framework marks the tree dirty after every executed tool call; `MarkDirty` is optional and never required**");

        var commands = AllowedGenericCommands;
        var generic = "- Generic commands (`ExecuteCommandOnNode` / `ExecuteCommandById`): ";
        sb.AppendLine(generic + (commands.Count > 0
            ? $"restricted to {string.Join(", ", commands.OrderBy(c => c, StringComparer.Ordinal))}"
            : "**disabled entirely** (nothing is allowlisted)"));
        sb.AppendLine();
    }

    private void AppendToolSwitches(StringBuilder sb)
    {
        var registry = ToolRegistry;
        var disabled = DisabledToolNames
            .Where(name => registry.TryGet(name, out var registration)
                && !registration.Descriptor.IgnoreToolSwitch)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        sb.AppendLine("### Tools switched off by the host");
        sb.AppendLine();
        if (disabled.Length == 0)
        {
            sb.AppendLine("None — every registered tool is available.");
        }
        else
        {
            sb.AppendLine("These are **not offered** to you. Do not attempt to call them, and do not treat their absence as temporary:");
            foreach (var name in disabled)
                sb.AppendLine($"- `{name}`");
        }
        sb.AppendLine();
    }

    private void AppendBudgets(StringBuilder sb)
    {
        var (toolCalls, readCalls, writeCalls) = CreateToolkit().CallUsage;

        sb.AppendLine("### Call budgets");
        sb.AppendLine();

        // Bypass does not enforce the three call-count caps (WorkflowAgentToolkit.CheckInvocation), so
        // printing "cap 200" there would describe a wall the model cannot hit. The token line keeps its
        // normal rendering: it is the one budget Bypass still applies.
        if (_permission.Mode == AgentPermissionMode.Bypass)
        {
            sb.AppendLine("- Tool calls / read-only (query) calls / mutating calls: **not enforced in Bypass mode**");
        }
        else
        {
            AppendBudgetLine(sb, "Tool calls", toolCalls, MaxToolCalls);
            AppendBudgetLine(sb, "Read-only (query) calls", readCalls, MaxReadToolCalls);
            AppendBudgetLine(sb, "Mutating calls", writeCalls, MaxWriteToolCalls);
        }

        AppendBudgetLine(sb, "Tokens", TotalTokens, MaxTokens);
        sb.AppendLine();
    }

    /// <summary>
    /// One budget line. The usage figure appears only once the band is non-zero — below that the model has
    /// nothing to act on, and leaving it out is what keeps an idle turn from rendering different text.
    /// </summary>
    private static void AppendBudgetLine(StringBuilder sb, string label, long used, int? cap)
    {
        if (!cap.HasValue)
        {
            sb.AppendLine($"- {label}: no cap");
            return;
        }

        var percent = cap.Value > 0 ? (int)Math.Min(100L, used * 100 / cap.Value) : 0;
        if (percent < 80)
        {
            sb.AppendLine($"- {label}: cap {cap.Value}");
            return;
        }

        var state = percent >= 100
            ? "**spent — no further calls are accepted until it is reset**"
            : "**near the limit**";
        sb.AppendLine($"- {label}: {used}/{cap.Value}, {state}");
    }

    private void AppendInteractionSafetyPolicy(StringBuilder sb, bool supersedes)
    {
        // There is no "no policy" state under modes: every mode has text, Plan included. So the only thing
        // the envelope has to say here is that a frozen policy has moved on.
        if (supersedes)
        {
            sb.AppendLine("### Permission mode or rules changed (replaces the section above)");
            sb.AppendLine();
            sb.AppendLine("> The policy above no longer applies — **the following replaces it**.");
            sb.AppendLine();
        }

        sb.AppendLine(BuildInteractionSafetyPrompt());
    }

    private void AppendOutputLanguageDirective(StringBuilder sb, bool supersedes)
    {
        if (_outputLanguage is null) return;

        if (supersedes)
        {
            sb.AppendLine("### Output language changed (replaces the Output Language section above)");
            sb.AppendLine();
        }
        AppendOutputLanguageDirective(sb);
        sb.AppendLine();
    }

    private void AppendCustomToolGuidance(StringBuilder sb, int fromLength)
    {
        if (_customToolPrompt.Length <= fromLength) return;

        sb.AppendLine("### Guidance for tools registered since startup (the part after the Custom Tools section above)");
        sb.AppendLine();
        sb.AppendLine(_customToolPrompt.ToString(fromLength, _customToolPrompt.Length - fromLength).TrimEnd());
        sb.AppendLine();
    }

    /// <summary>
    /// Types registered after the skeleton was built. The catalogue in the skeleton names every type the
    /// model may meet, and a type registered later would otherwise be invisible until the agent stumbles on
    /// it — <c>GetComponentContext</c> answers 404 for a type it was never told about.
    /// </summary>
    private void AppendRegisteredTypeDelta(StringBuilder sb, SkeletonReceipt receipt)
    {
        var added = new List<string>();
        CollectAdded(added, CustomerEnums, receipt.Enums, "enum");
        CollectAdded(added, CustomerInterfaces, receipt.Interfaces, "interface");
        CollectAdded(added, CustomerComponents, receipt.Components, "component");
        CollectAdded(added, CustomerData, receipt.Data, "data");
        if (added.Count == 0) return;

        sb.AppendLine("### Types registered since startup");
        sb.AppendLine();
        sb.AppendLine("> The catalogue above was a startup snapshot. These were added afterwards and are available now.");
        sb.AppendLine();
        foreach (var line in added) sb.AppendLine(line);
        sb.AppendLine();
    }

    private static void CollectAdded(
        List<string> into, Dictionary<AgentLanguages, HashSet<Type>> source,
        HashSet<string> alreadyListed, string kind)
    {
        foreach (var set in source.Values)
            foreach (var t in set)
            {
                var name = t.FullName ?? t.Name;
                if (alreadyListed.Contains(name)) continue;
                into.Add($"- `{name}` (customer {kind})");
            }
    }

    /// <summary>Version of the combined tool catalog from every source in this scope.</summary>
}

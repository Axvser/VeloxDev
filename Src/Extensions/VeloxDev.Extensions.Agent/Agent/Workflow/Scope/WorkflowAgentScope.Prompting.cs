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
    // ── Interaction safety prompt ───────────────────────────────────────────

    private string BuildInteractionSafetyPrompt()
    {
        var mode = _permission.Mode;

        var sb = new StringBuilder();
        sb.AppendLine("## Permission Mode and Rules");
        sb.AppendLine();

        // ── 跨模式不变的那一半：宿主边界与选择器约束 ──
        var shared = AgentEmbeddedResources.ReadSafety(SystemName, "Shared");
        if (!string.IsNullOrWhiteSpace(shared))
            sb.AppendLine(shared!.TrimEnd());

        sb.AppendLine();

        // ── 这一模式的规则 ──
        var modeFile = AgentEmbeddedResources.ReadSafety(SystemName, mode.ToString());
        if (!string.IsNullOrWhiteSpace(modeFile))
            sb.AppendLine(modeFile!.TrimEnd());

        // ── 宿主自定义覆盖（优先级最高） ──
        if (_modePromptOverrides.TryGetValue(mode, out var custom) && !string.IsNullOrWhiteSpace(custom))
        {
            sb.AppendLine();
            sb.AppendLine("#### Host-Configured Additional Rules (take priority over all defaults above)");
            sb.AppendLine(custom.TrimEnd());
        }

        // ── 这一模式对每类动作的答案，以及宿主的确定性规则 ──
        sb.AppendLine();
        sb.AppendLine("| Action category | In this mode |");
        sb.AppendLine("| --- | --- |");
#if NET5_0_OR_GREATER
        foreach (var category in Enum.GetValues<AgentActionCategory>())
#else
        foreach (var category in (AgentActionCategory[])Enum.GetValues(typeof(AgentActionCategory)))
#endif
        {
            var decision = AgentPermissionPolicy.ModeDefault(mode, category);
            sb.AppendLine($"| {category} | {Word(decision)} |");
        }

        if (_permission.Rules.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**Host rules (precedence: deny > ask > allow > the table above):**");
            foreach (var rule in _permission.Rules)
                sb.AppendLine($"- `{rule.Decision}` `{rule.Pattern}`");
        }

        sb.AppendLine();
        sb.AppendLine($"> Active permission mode: **{mode}** (set by the host via `WithPermissionMode(AgentPermissionMode.{mode})`). A refused call names the mode that refused it — do not retry it and do not look for another tool that makes the same change; hand the mode switch to the user instead.");
        return sb.ToString();
    }

    private static string Word(PermissionDecision decision) => decision switch
    {
        PermissionDecision.Allow => "runs",
        PermissionDecision.Ask => "asks first",
        _ => "refused",
    };

    /// <summary>
    /// A global, language-agnostic recovery protocol injected into both prompt modes.
    /// Gives the Agent a deterministic procedure when a tool returns error/rejected,
    /// and tells it that some tools may be disabled by host policy.
    /// </summary>
    private string BuildFailureHandlingProtocol()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Failure Handling Protocol (apply on every error or refusal)");
        sb.AppendLine();
        sb.AppendLine("When a tool returns `status:\"error\"`:");
        sb.AppendLine("1. Read `code`, `message`, and `details` when present — they name the cause. A hint or preferred alternative may point to another tool; connection rejections use `code:\"connection_rejected\"` with `details.reasons`, `details.hint`, and optional `details.preferredAlternative` / `details.senderProperty` / `details.receiverProperty`.");
        sb.AppendLine("2. Do not retry the same call with the same arguments.");
        sb.AppendLine("3. Verify current state first (`ListNodes`, `GetNodeDetail`, `ListSlotProperties`) before any retry — indices and IDs shift after structural changes.");
        sb.AppendLine("4. If `details.hint` or `details.preferredAlternative` names another tool, switch to it.");
        sb.AppendLine("5. If you still cannot make progress after two attempts, stop and ask the user via `RequestConfirmation` when that tool is offered, or report the blocker plainly in your reply. Do not loop silently.");
        sb.AppendLine();
        sb.AppendLine("### When a call limit is reached");
        sb.AppendLine();
        sb.AppendLine("A refusal that names a **limit** is a hard stop, not a retryable error. Once the budget is spent, every other tool call is refused until it is reopened; only `ResetToolCallLimit` remains available.");
        sb.AppendLine();
        sb.AppendLine("1. **Do not retry the refused tool**, and do not switch to another tool hoping it is exempt — they all go through the same budget.");
        sb.AppendLine("2. **Do not tell the user you will continue.** You cannot widen your own budget, and saying otherwise is a promise you cannot keep.");
        sb.AppendLine("3. Call **`ResetToolCallLimit`**. It puts the question to the user and waits for their answer; only their agreement reopens the budget.");
        sb.AppendLine("4. If they decline, stop and report: what you completed, what is still outstanding, and that the limit is why you stopped. Let them raise or reset it themselves.");
        sb.AppendLine();
        sb.AppendLine("> Some tools may be **disabled by host policy** (e.g. `ExecuteNode`, `ExecuteCommandOnNode`, `ExecuteCommandById`). If a tool returns a `disabled by host policy` error, do not work around it — report it and let the user enable it if needed.");
        return sb.ToString();
    }

    /// <summary>Registers enum types the Agent should know about.</summary>
    /// <param name="enums">The enum types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope WithEnums(Type[] enums, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerEnums.TryGetValue(lang, out var set))
        {
            foreach (var item in enums) set.Add(item);
        }
        else
        {
            CustomerEnums[lang] = [.. enums];
        }
        BumpVersion();
        return this;
    }

    /// <summary>Registers interface types the Agent should know about.</summary>
    /// <param name="interfaces">The interface types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope WithInterfaces(Type[] interfaces, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerInterfaces.TryGetValue(lang, out var set))
        {
            foreach (var item in interfaces) set.Add(item);
        }
        else
        {
            CustomerInterfaces[lang] = [.. interfaces];
        }
        BumpVersion();
        return this;
    }

    /// <summary>Registers component types the Agent should know about.</summary>
    /// <param name="components">The component types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope WithComponents(Type[] components, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerComponents.TryGetValue(lang, out var set))
        {
            foreach (var item in components) set.Add(item);
        }
        else
        {
            CustomerComponents[lang] = [.. components];
        }
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers value-object / data types (e.g. custom Anchor-like structs, size records)
    /// so the Agent understands their structure as plain data, not as interactive components.
    /// </summary>
    public WorkflowAgentScope WithData(Type[] dataTypes, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerData.TryGetValue(lang, out var set))
        {
            foreach (var item in dataTypes) set.Add(item);
        }
        else
        {
            CustomerData[lang] = [.. dataTypes];
        }
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers every type the compiled agent context tree carries under the customer root: its components
    /// (filed by the four component interfaces), its enums, its interfaces and its data types.
    /// </summary>
    /// <param name="language">Override language for this call; if <c>null</c> the global default set by <see cref="WithPromptLanguage"/> is used.</param>
    /// <remarks>
    /// <para>
    /// Discovery used to mean scanning an assembly's types and then walking their members to infer the enums,
    /// interfaces and value objects they reference. The context tree is built by walking the compilation and
    /// already classifies types by the same four component interfaces, so this is a set of directory listings.
    /// </para>
    /// <para>
    /// What gets registered is what the generator admitted. A type nothing annotated, no component interface
    /// reaches and no member references is not in the tree, and it is not registered here either — there would be
    /// no context to render for it.
    /// </para>
    /// <para>
    /// Framework types are never registered as customer types: they live under <c>Framework/</c>, and only
    /// <c>Customer/</c> is read.
    /// </para>
    /// </remarks>
    public WorkflowAgentScope WithAutoDiscovery(AgentLanguages? language = null)
    {
        var lang = Resolve(language);

        RegisterDiscovered(lang, CustomerEnums, $"{AIContextTreeRegistry.CustomerRoot}/Enums");
        RegisterDiscovered(lang, CustomerInterfaces, $"{AIContextTreeRegistry.CustomerRoot}/Interfaces");
        RegisterDiscovered(lang, CustomerData, $"{AIContextTreeRegistry.CustomerRoot}/Data");

        // 组件按四个接口分成四个目录，逐个收。
        foreach (var kind in AIContextDirectory.Shared.List($"{AIContextTreeRegistry.CustomerRoot}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;
            RegisterDiscovered(lang, CustomerComponents, $"{AIContextTreeRegistry.CustomerRoot}/Components/{kind.Name}");
        }

        BumpVersion();
        return this;
    }

    /// <summary>Registers every type entry under one directory into one of the customer sets.</summary>
    private void RegisterDiscovered(AgentLanguages lang, Dictionary<AgentLanguages, HashSet<Type>> sets, string directoryPath)
    {
        foreach (var name in TreeTypeNames(directoryPath))
        {
            // 目录里的类型一定注册过访问器，所以这里拿到的是 typeof 字面量，不是反射查找的结果。
            if (AgentTypeResolver.ResolveType(name) is not { } type) continue;
            if (!_globallyDiscoveredTypes.Add(type)) continue; // 已经注册过（含换语言重复调用）

            if (sets.TryGetValue(lang, out var set)) set.Add(type);
            else sets[lang] = [type];
        }
    }

    /// <summary>
    /// Provides full context using the global default language set by <see cref="WithPromptLanguage"/>.
    /// </summary>
    public string ProvideAllContexts() => ProvideAllContexts(_defaultLanguage);

    /// <summary>Provides the full context in <paramref name="language"/>.</summary>
    public string ProvideAllContexts(AgentLanguages language)
    {
        var result = new StringBuilder();

        result.AppendLine("# Workflow Agent Context");
        result.AppendLine();
        result.AppendLine("> Agent can learn about the structure of the Workflow Framework and the data types its components use.");
        result.AppendLine("> Agent can read source code from https://github.com/Axvser/VeloxDev");
        result.AppendLine();

        // ── Built-in References ──
        result.AppendLine(AgentEmbeddedResources.ReadAllReferences(SystemName, language).TrimEnd());
        result.AppendLine();

        result.AppendLine("## Framework Context");
        result.AppendLine();
        result.AppendLine(ProvideFrameworkContext(language));
        result.AppendLine();
        result.AppendLine("## Framework Data Types");
        result.AppendLine();
        result.AppendLine(ProvideFrameworkDataContext(language));
        result.AppendLine();
        result.AppendLine("## Customer Context");
        result.AppendLine();
        result.AppendLine(ProvideCustomerContext());
        result.AppendLine();
        result.AppendLine("## Customer Data Types");
        result.AppendLine();
        result.AppendLine(ProvideCustomerDataContext());
        result.AppendLine();

        // ── Failure Handling Protocol ──
        result.AppendLine(BuildFailureHandlingProtocol());

        // ── Custom Tools ──
        AppendCustomToolsSection(result);

        // ── Interaction Safety Policy ──
        result.AppendLine(BuildInteractionSafetyPrompt());

        // ── Built-in Skills ──
        AppendEmbeddedSkills(result);
        AppendOutputLanguageDirective(result);
        CaptureSkeletonReceipt();
        return SessionRouter.TransformPrompt(result.ToString());
    }

    /// <summary>
    /// Provides a minimal system prompt for progressive context disclosure.
    /// Only includes a brief overview and instructs the Agent to use
    /// GetWorkflowSummary / GetComponentContext / ListComponentCommands
    /// to discover details on demand, reducing initial token overhead.
    /// </summary>
    /// <summary>Provides a progressive context prompt using the global default language set by <see cref="WithPromptLanguage"/>.</summary>
    public string ProvideProgressiveContextPrompt() => ProvideProgressiveContextPrompt(_defaultLanguage);

    /// <summary>
    /// Provides the progressive context prompt. The prompt text is English; <paramref name="language"/>
    /// is retained for source compatibility.
    /// </summary>
    public string ProvideProgressiveContextPrompt(AgentLanguages language)
    {
        // graph scope 的工具提供者必须在骨架渲染前物化，否则它们的说明文字进不了这一份快照。
        EnsureScopedTools();

        var result = new StringBuilder();

        result.AppendLine("# Workflow Agent Context (Progressive)");
        result.AppendLine();
        result.AppendLine("> You are an Agent that fully operates a visual workflow editor via tools.");
        result.AppendLine();

        // ── Global Behavioral Constraints ──
        result.AppendLine("## Behavioral Constraints");
        result.AppendLine();
        result.AppendLine("These constraints apply to all operations.");
        result.AppendLine();
        result.AppendLine("### 0. How the framework reports results — read this first");
        result.AppendLine("Most tools return a JSON object. A failed or refused call returns `{\"status\":\"error\",\"code\":\"…\",\"message\":\"…\",\"details\":{…}}`.");
        result.AppendLine("- Read `code` to classify the failure and `message` for the cause; `details` carries structured diagnostics when present.");
        result.AppendLine("- A rejected connection uses `code: \"connection_rejected\"` with `details.reasons`, `details.hint`, and optional `details.preferredAlternative` / `details.senderProperty` / `details.receiverProperty`.");
        result.AppendLine("- Successful payloads use `status: \"ok\"` or their documented shape; other statuses such as `full`, `diff`, `stale`, and `truncated` are results, not errors.");
        result.AppendLine("Treat `error` results as actionable feedback and recover from them deliberately.");
        result.AppendLine();
        result.AppendLine("### 1. Mount-before-operate");
        result.AppendLine("Nodes must be added to the Tree (via `CreateNode`) before any operation on their internals.");
        result.AppendLine("Most operations on an unmounted node (`Parent == null`) result in **silent no-op** — the framework returns without error and the operation has no effect.");
        result.AppendLine("Always use a `nodeIndex` or `runtimeId` obtained from `ListNodes` / `CreateNode` to reference nodes.");
        result.AppendLine();
        result.AppendLine("### 2. Delete cascading (do not pre-clean)");
        result.AppendLine("Deleting a node (`DeleteNode`) removes its slots and their links atomically in one undoable action; deleting a slot (`DeleteSlot`) removes the links touching it.");
        result.AppendLine("You do not need to call `DisconnectSlots` or `DeleteSlot` before `DeleteNode`.");
        result.AppendLine();
        result.AppendLine("### 3. Connection auto-dedup");
        result.AppendLine("When connecting two nodes that already share a same-direction connection, the framework silently replaces the old connection.");
        result.AppendLine("You do not need to call `DisconnectSlots` before `ConnectSlots` for the same node pair.");
        result.AppendLine();
        result.AppendLine("### 4. Reference integrity");
        result.AppendLine("Node indices shift after `CreateNode`, `DeleteNode`, `DeleteSlot`. Always refresh after structural changes.");
        result.AppendLine("Runtime IDs are stable for the lifetime of a component, except SlotEnumerator slots which are rebuilt on selector change.");
        result.AppendLine();
        result.AppendLine("### 5. Property patching — pick the tool by intent");
        result.AppendLine("`PatchNodeProperties` / `PatchComponentById` are rejecting patchers: each property gets an entry with status `ok`, `skipped`, `rejected`, or `error` and a `reason`. A partial success returns `{status:\"ok\", message, details:[...]}`; if every property is refused or errors, the call returns the standard error envelope with those entries under `details.items`. Use the table instead of guessing:");
        result.AppendLine();
        result.AppendLine("| Intent | Use this tool | If it rejects / errors |");
        result.AppendLine("|---|---|---|");
        result.AppendLine("| Position / anchor | `SetNodePosition` | call `GetNodeDetail` to read the current Layer, then retry |");
        result.AppendLine("| Size | `ResizeNode` | ensure width/height > 0; a zero size makes a node invisible |");
        result.AppendLine("| Slot channel | `SetSlotChannel` | read the slot's current channel via `GetNodeDetail` |");
        result.AppendLine("| SlotEnumerator selector | `SetEnumSlotCollection` | verify the type is in `allowedSelectorTypes`; never patch it directly |");
        result.AppendLine("| Add / remove collection slot | `AddSlotToCollection` / `RemoveSlotFromCollection` | — |");
        result.AppendLine("| Plain custom property | `PatchNodeProperties` | read the entry's `reason`; if it says `command-backed`, use the dedicated tool it names |");
        result.AppendLine();
        result.AppendLine("The patcher rejects framework-managed, slot, slot-collection, SlotEnumerator, command-backed, and `[SlotSelectors]`-marked properties by code — see Forbidden Properties for the full list. Do not try to work around these refusals.");
        result.AppendLine();
        result.AppendLine("### 6. Prefer mutate in-place; fall back to delete+recreate when needed");
        result.AppendLine("Always prefer in-place mutation over delete+recreate. Deleting a node destroys its identity, all slots, and all connections.");
        result.AppendLine("The following changes are all possible **without** deleting the node:");
        result.AppendLine("- Change properties → `PatchNodeProperties` / `PatchComponentById`");
        result.AppendLine("- Change SlotEnumerator selector type → `SetEnumSlotCollection` (on the existing node)");
        result.AppendLine("- Add/remove slots → `AddSlotToCollection` / `RemoveSlotFromCollection` / `CreateSlotOnNode`");
        result.AppendLine("- Resize → `ResizeNode`");
        result.AppendLine("- Reposition → `SetNodePosition` / `MoveNode`");
        result.AppendLine("- Reconnect → `ConnectByProperty` (or `ConnectSlots`; see §3). Call `DisconnectSlots` first only when you need the old link removed explicitly");
        result.AppendLine("Only use `DeleteNode` when the user explicitly asks to remove a node, or when in-place mutation is genuinely impossible (e.g. the node type itself must change). If a patch is rejected, first try the suggested alternative tool; if that also fails, delete+recreate is acceptable as a last resort.");
        result.AppendLine();
        result.AppendLine(BuildFailureHandlingProtocol());
        result.AppendLine();

        // ── Built-in References ──
        result.AppendLine(AgentEmbeddedResources.ReadAllReferences(SystemName, language).TrimEnd());
        result.AppendLine();

        result.AppendLine("## Registered Component Types");
        result.AppendLine();
        foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Interfaces"))
            result.AppendLine($"- `{name}` (framework interface)");
        foreach (var kind in AIContextDirectory.Shared.List($"{AIContextTreeRegistry.FrameworkRoot}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;
            foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Components/{kind.Name}"))
                result.AppendLine($"- `{name}` (framework base class)");
        }
        foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Data"))
            result.AppendLine($"- `{name}` (framework data)");
        foreach (var kvp in CustomerEnums)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer enum)");
        }
        foreach (var kvp in CustomerInterfaces)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer interface)");
        }
        foreach (var kvp in CustomerComponents)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer component)");
        }
        foreach (var kvp in CustomerData)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer data)");
        }

        result.AppendLine();
        result.AppendLine("## Registered Component Summaries (one line each)");
        result.AppendLine();
        result.AppendLine("Only one-line summaries are preloaded; full property/command tables are intentionally not preloaded, to keep the prompt small and accurate.");
        result.AppendLine();
        result.AppendLine("When a type's shape matters — you are about to set a property or invoke a command — and its full property/command table is not already in your context, call **GetComponentContext** with its full type name (e.g. `GetComponentContext(\"Demo.ViewModels.HttpNodeViewModel\")`) before writing. Never guess a type's shape from its name or from its one-line summary.");
        result.AppendLine();
        AppendPreloadedComponentSummaries(result);
        result.AppendLine();

        // ── Custom Tools ──
        AppendCustomToolsSection(result);

        // ── Interaction Safety Policy ──
        result.AppendLine(BuildInteractionSafetyPrompt());

        // ── Built-in Skills ──
        AppendEmbeddedSkills(result);
        AppendOutputLanguageDirective(result);
        CaptureSkeletonReceipt();
        return SessionRouter.TransformPrompt(result.ToString());
    }

    /// <summary>
    /// Injects the <see cref="WithTools"/> / <see cref="WithQueryTools"/> <c>promptContext</c> text
    /// (if any) as a "Custom Tools" section so the Agent knows when and how to use them.
    /// </summary>
    private void AppendCustomToolsSection(StringBuilder result)
    {
        if (_customToolPrompt.Length == 0) return;
        result.AppendLine("## Custom Tools");
        result.AppendLine();
        result.AppendLine(_customToolPrompt.ToString().TrimEnd());
        result.AppendLine();
    }

    private void AppendOutputLanguageDirective(StringBuilder result)
    {
        if (_outputLanguage is null) return;
        var displayName = _outputLanguage.Value.GetDisplayName();
        var langCode = _outputLanguage.Value.ToLanguageCode();
        result.AppendLine();
        result.AppendLine("## Output Language");
        result.AppendLine();
        result.AppendLine($"> **Always use {displayName} ({langCode}) for ALL output**, including:");
        result.AppendLine($"> - Every conversational reply to the user.");
        result.AppendLine($"> - The `prompt` argument of `RequestSelection` and the `description` argument of `RequestConfirmation`.");
        result.AppendLine($"> - Any human-readable text embedded inside tool call arguments.");
        result.AppendLine($"> This rule overrides any language implied by the source material or documentation.");
    }

    /// <summary>
    /// Renders the framework's own context blocks: its enums, its component interfaces and its components.
    /// </summary>
    /// <param name="language">The language to render descriptions in.</param>
    /// <returns>The Markdown blocks, concatenated.</returns>
    /// <remarks>
    /// The set of types is the tree's <c>Framework/</c> directories rather than a hand-kept list, so a framework
    /// type that gains an <c>[AgentContext]</c> shows up here without anyone remembering to add it.
    /// </remarks>
    public string ProvideFrameworkContext(AgentLanguages language = AgentLanguages.English)
    {
        var result = new StringBuilder();
        var root = AIContextTreeRegistry.FrameworkRoot;

        foreach (var name in TreeTypeNames($"{root}/Enums"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetEnumContext(t, language));
        }
        foreach (var name in TreeTypeNames($"{root}/Interfaces"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetInterfaceContext(t, language));
        }
        foreach (var kind in AIContextDirectory.Shared.List($"{root}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;

            foreach (var name in TreeTypeNames($"{root}/Components/{kind.Name}"))
            {
                if (AgentTypeResolver.ResolveType(name) is { } t)
                    result.AppendLine(AgentContextCollector.GetClassContext(t, language));
            }
        }

        return result.ToString();
    }

    /// <summary>Renders the developer-registered types' context, each in the language it was registered under.</summary>
    public string ProvideCustomerContext()
    {
        var result = new StringBuilder();

        foreach (var kvp in CustomerEnums)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetEnumContext(framework, kvp.Key));
            }
        }
        foreach (var kvp in CustomerInterfaces)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetInterfaceContext(framework, kvp.Key));
            }
        }
        foreach (var kvp in CustomerComponents)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetClassContext(framework, kvp.Key));
            }
        }

        return result.ToString();
    }

    private WorkflowAgentToolkit? _toolkit;

    /// <summary>
    /// The call ledger of the scope that spawned this one, or <c>null</c> when this scope owns the session's
    /// tool-call allowance. Set by the sub-agent subsystem while it assembles a child, before the child's
    /// toolkit is built.
    /// <para>
    /// Chaining rather than copying, because a copy taken at spawn time would freeze the parent's spend: a
    /// second child spawned a minute later would be measured against a stale number and the tree's total
    /// would exceed the allowance without any counter noticing.
    /// </para>
    /// </summary>
    internal ToolCallLedger? ParentLedger { get; set; }

    /// <summary>
    /// The scope's <see cref="WorkflowAgentToolkit"/>, providing MAF-compatible <see cref="AITool"/>
    /// instances for full operational control over the scoped tree.
    /// <para>
    /// There is exactly one toolkit per scope, created on first use. It owns mutable state — the call
    /// ledger the budgets are enforced against and the state tracker behind <c>GetWorkflowState</c> — so
    /// handing out a fresh instance per call would silently give each caller its own budget and state
    /// history.
    /// </para>
    /// </summary>
    public WorkflowAgentToolkit CreateToolkit()
    {
        EnsureScopedTools();
        return _toolkit ??= new WorkflowAgentToolkit(this, ParentLedger);
    }

    /// <summary>
    /// Materializes the <see cref="IAgentToolProvider"/> instances registered in the tree's graph scope into
    /// this scope's custom-tool groups.
    /// <para>
    /// Runs once, before the first toolkit or prompt is built, so the contributed tools follow the ordinary
    /// custom-tool path: tracked wrapping, budgets, sub-agent grants and prompt guidance all apply. A spawned
    /// child skips this — its parent's <c>GrantCustomToolsTo</c> already handed down the granted subset.
    /// </para>
    /// </summary>
    internal void EnsureScopedTools()
    {
        if (scopedToolsMaterialized || isSpawnedChild) return;

        var providers = AgentServiceLookup.All<IAgentToolProvider>(Tree);
        if (providers.Count == 0) return;

        foreach (var provider in providers)
        {
            var tools = provider.CreateTools();
            if (tools is null || tools.Count == 0) continue;

            if (provider.QueryOnly) WithQueryTools(provider.PromptContext, [.. tools]);
            else WithTools(provider.PromptContext, [.. tools]);
        }

        // 任一 provider 抛错时不置位：下一次调用还会重试，而不是把半份工具面当成完整结果。
        scopedToolsMaterialized = true;
    }

    /// <summary>
    /// Returns media limits with the transcoder registered in the tree's graph scope filled in when
    /// <paramref name="options"/> has none. An explicit <see cref="AgentMediaOptions.Transcoder"/> wins.
    /// </summary>
    /// <param name="options">The options to use, or <see langword="null"/> for the shipped defaults.</param>
    /// <returns>The options with a transcoder when one could be resolved; otherwise the input unchanged.</returns>
    public AgentMediaOptions CreateMediaOptions(AgentMediaOptions? options = null)
    {
        options ??= AgentMediaOptions.CreateDefault();
        if (options.Transcoder is null)
            options.Transcoder = AgentServiceLookup.Get<IAgentMediaTranscoder>(Tree);
        return options;
    }

    /// <summary>
    /// Asks the compiled run that owns <paramref name="context"/> to stop, when this scope started it through
    /// <c>StartCompiledWorkflow</c> or <c>ContinueCompiledWorkflow</c>.
    /// </summary>
    /// <param name="context">The run's session — the object the host's session configuration received.</param>
    /// <returns>
    /// <see langword="true"/> when a background run was found and its cancellation was requested;
    /// <see langword="false"/> for a run this scope does not hold, such as the synchronous
    /// <c>RunCompiledWorkflow</c> entry, whose lifetime belongs to the tool call waiting on it.
    /// </returns>
    /// <remarks>
    /// The handle-taking <c>StopCompiledRun</c> tool is the Agent's own way in. A host UI that never saw the
    /// handle — because the Agent started the run — has only the session it configured, so this is the seam that
    /// lets its run manager stop that task without inventing a handle.
    /// </remarks>
    public bool TryStopRun(IRuntimeContext context)
    {
        if (context is null) return false;
        return CreateToolkit().TryStopRun(context);
    }

    /// <summary>
    /// Convenience method: returns all tools ready for use with <c>ChatOptions.Tools</c> or
    /// <c>AsAIAgent(tools: ...)</c>.
    /// <para>
    /// Prefer <see cref="CreateContextProvider"/> when the tool set must follow the scope's state: this
    /// snapshot is computed once and does not pick up later registrations.
    /// </para>
    /// </summary>
    public IList<AITool> ProvideTools() => CreateToolkit().CreateTools();

    /// <summary>
    /// Convenience method: returns only the tools in the given
    /// <see cref="WorkflowToolCategory"/> flags. Use this to shrink the tool surface exposed to
    /// the LLM (lower token cost, better tool-selection accuracy). Custom tools registered via
    /// <see cref="WithTools"/> are always included.
    /// </summary>
    public IList<AITool> ProvideTools(WorkflowToolCategory categories) => CreateToolkit().CreateTools(categories);
}

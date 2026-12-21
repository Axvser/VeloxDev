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
    private void AppendArchitectureRules(StringBuilder result)
    {
        result.AppendLine("## Workflow Architecture");
        result.AppendLine();
        result.AppendLine("- `DeleteNode` removes the node together with its slots and connected links in one operation; `DeleteSlot` removes the links touching the slot.");
        result.AppendLine("- Connection commands handle channel validation and same-direction replacement: connecting an already-connected pair replaces the previous same-direction link.");
        result.AppendLine("- Typed slot properties and slot collections are created, added and removed by the source-generated node lifecycle. A `SlotEnumerator` generates slots from its selected selector; changing the selector rebuilds those slots and invalidates their previous indices and runtime IDs.");
        result.AppendLine("- A node must be mounted in the tree through `CreateNode` before it can be edited; operations on an unmounted node or slot may be no-ops.");
        result.AppendLine("- Structural mutations go through the command pipeline and are undoable; position, size, slot-channel and direct property writes record no undo history.");
        result.AppendLine("- Operations that change topology can shift node indices and invalidate cached slot indices and some slot runtime IDs. `RuntimeId` stays stable for a component except for rebuilt `SlotEnumerator` slots.");
    }

    public string ProvideProgressiveContextPrompt() => ProvideProgressiveContextPrompt(Config.PromptLanguage);

    public string ProvideProgressiveContextPrompt(AgentLanguages language)
    {
        EnsureScopedTools();

        var result = new StringBuilder();
        result.AppendLine("# Workflow Agent Context");
        result.AppendLine();
        AppendArchitectureRules(result);
        return SessionRouter.TransformPrompt(result.ToString());
    }

    public string ProvideAllContexts() => ProvideAllContexts(Config.PromptLanguage);

    public string ProvideAllContexts(AgentLanguages language)
    {
        EnsureScopedTools();

        var result = new StringBuilder();
        result.AppendLine("# Workflow Agent Context");
        result.AppendLine();
        AppendArchitectureRules(result);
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
        return SessionRouter.TransformPrompt(result.ToString());
    }

    /// <summary>Registers enum types the Agent should know about.</summary>
    /// <param name="enums">The enum types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope SetEnums(Type[] enums, AgentLanguages? language = null)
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
    public WorkflowAgentScope SetInterfaces(Type[] interfaces, AgentLanguages? language = null)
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
    public WorkflowAgentScope SetComponents(Type[] components, AgentLanguages? language = null)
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
    public WorkflowAgentScope SetData(Type[] dataTypes, AgentLanguages? language = null)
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
    /// <param name="language">Override language for this call; if <c>null</c> the global default from <c>Config.PromptLanguage</c> is used.</param>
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
    public WorkflowAgentScope SetAutoDiscovery(AgentLanguages? language = null)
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
                result.AppendLine(AgentContextCollector.GetEnumContext(t, language, Permissions));
        }
        foreach (var name in TreeTypeNames($"{root}/Interfaces"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetInterfaceContext(t, language, Permissions));
        }
        foreach (var kind in AIContextDirectory.Shared.List($"{root}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;

            foreach (var name in TreeTypeNames($"{root}/Components/{kind.Name}"))
            {
                if (AgentTypeResolver.ResolveType(name) is { } t)
                    result.AppendLine(AgentContextCollector.GetClassContext(t, language, Permissions));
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
                result.AppendLine(AgentContextCollector.GetEnumContext(framework, kvp.Key, Permissions));
            }
        }
        foreach (var kvp in CustomerInterfaces)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetInterfaceContext(framework, kvp.Key, Permissions));
            }
        }
        foreach (var kvp in CustomerComponents)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetClassContext(framework, kvp.Key, Permissions));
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
        if (scopedToolsMaterialized || isSpawnedChild || scopedToolsMaterializing) return;

        // BumpVersion 在 SetTools/SetQueryTools 内触发 Changed；宿主回调若重入工具面，不能再物化一轮。
        scopedToolsMaterializing = true;
        try
        {
            var providers = AgentServiceLookup.All<IAgentToolProvider>(Tree);
            if (providers.Count == 0) return;

            foreach (var provider in providers)
            {
                var tools = provider.CreateTools();
                if (tools is null || tools.Count == 0) continue;

                if (provider.QueryOnly) SetQueryTools(provider.PromptContext, [.. tools]);
                else SetTools(provider.PromptContext, [.. tools]);
            }

            // 任一 provider 抛错时不置位：下一次调用还会重试，而不是把半份工具面当成完整结果。
            scopedToolsMaterialized = true;
        }
        finally
        {
            scopedToolsMaterializing = false;
        }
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
    /// <see cref="SetTools"/> are always included.
    /// </summary>
    public IList<AITool> ProvideTools(WorkflowToolCategory categories) => CreateToolkit().CreateTools(categories);
}

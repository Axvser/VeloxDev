using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.AI;

/// <summary>
/// Wraps a .NET object as a set of MAF-compatible <see cref="AITool"/> instances,
/// using <see cref="AgentPropertyAccessor"/>, <see cref="AgentMethodInvoker"/>,
/// <see cref="AgentCommandDiscoverer"/>, and <see cref="AgentContextReader"/> from Core.
/// <para>
/// This is a generic, non-workflow toolkit. For workflow-specific tools, use
/// <c>WorkflowAgentToolkit</c> instead.
/// </para>
/// <para>
/// Those helpers read a compiled context tree, so only a type the VeloxDev generator admitted — annotated,
/// or carrying an <c>ICommand</c> property, or implementing one of the four workflow component interfaces —
/// can be described or acted on. Any other object still gets the ten tools, and every one of them answers
/// that the type is not in the tree. That closed world is what makes the surface trimmable.
/// </para>
/// </summary>
/// <remarks>
/// Creates a toolkit that wraps the given target object.
/// </remarks>
/// <param name="target">The object to expose to the Agent.</param>
/// <param name="language">Language for <see cref="AgentContextAttribute"/> descriptions.</param>
/// <param name="rejectedProperties">Property names that should be rejected when patching.</param>
public sealed class AgentObjectToolkit(object target, AgentLanguages language = AgentLanguages.English, ISet<string>? rejectedProperties = null) : IAgentToolCallNotifier
{
    private readonly object _target = target ?? throw new ArgumentNullException(nameof(target));
    private readonly AgentLanguages _language = language;
    private readonly ISet<string>? _rejectedProperties = rejectedProperties;
    private int _toolCallCount;

    /// <inheritdoc />
    public event EventHandler<AgentToolCallEventArgs>? ToolCalled;

    /// <summary>
    /// Maximum number of tool calls allowed. <c>null</c> means unlimited.
    /// </summary>
    public int? MaxToolCalls { get; set; }

    /// <summary>Permission gate governing every tool this toolkit exposes.</summary>
    public AgentPermissionGate PermissionGate { get; } = new();

    private Func<string, string, Task<bool>>? _confirmationHandler;

    /// <summary>Registers the confirmation handler used when a permission rule asks about a call.</summary>
    public AgentObjectToolkit SetConfirmationHandler(Func<string, string, Task<bool>>? handler)
    {
        _confirmationHandler = handler;
        return this;
    }

    /// <summary>
    /// Creates all generic AI tools for the target object.
    /// Every tool is wrapped with <see cref="TrackedAIFunction"/> so that
    /// <see cref="IAgentToolCallNotifier.ToolCalled"/> is raised after each successful call; refusals and
    /// failures are carried by the pipeline's <c>AgentToolCallCompleted</c> events instead.
    /// </summary>
    public IList<AITool> CreateTools()
    {
        AITool? T(Delegate method, string name, AgentPermissions permissions)
        {
            var descriptor = new AgentToolDescriptor
            {
                Name = name,
                Source = new AgentToolSource(AgentToolSourceKind.Custom),
                RequiredPermissions = permissions,
                BudgetBucket = permissions == AgentPermissions.Observe
                    ? AgentToolBudgetBucket.Read
                    : AgentToolBudgetBucket.Write,
            };
            return descriptor.IsHiddenFromAgent
                ? null
                : new TrackedAIFunction(AIFunctionFactory.Create(method, name), Tools, Pipeline, descriptor);
        }

        var tools = new List<AITool>();
        void AddTool(Delegate method, string name, AgentPermissions permissions)
        {
            if (T(method, name, permissions) is { } tool) tools.Add(tool);
        }
        AddTool(GetComponentInfo, nameof(GetComponentInfo), AgentPermissions.Observe);
        AddTool(ListProperties, nameof(ListProperties), AgentPermissions.Observe);
        AddTool(GetProperty, nameof(GetProperty), AgentPermissions.Observe);
        AddTool(SetProperty, nameof(SetProperty), AgentPermissions.Modify);
        AddTool(PatchProperties, nameof(PatchProperties), AgentPermissions.Modify);
        AddTool(ListCommands, nameof(ListCommands), AgentPermissions.Observe);
        AddTool(ExecuteCommand, nameof(ExecuteCommand), AgentPermissions.Execute);
        AddTool(ListMethods, nameof(ListMethods), AgentPermissions.Observe);
        AddTool(InvokeMethod, nameof(InvokeMethod), AgentPermissions.Execute);
        AddTool(ResolveType, nameof(ResolveType), AgentPermissions.Observe);
        return tools;
    }

    // ────────────────────────── Tracking ──────────────────────────
    internal void RecordExecuted(AgentToolCallCompleted completed)
    {
        var count = Interlocked.Increment(ref _toolCallCount);
        ToolCalled?.Invoke(this, new AgentToolCallEventArgs(
            completed.ToolName, completed.Result, count, completed.Outcome));
    }


    private AgentPipeline? _pipeline;
    private ToolPipeline? _tools;

    /// <summary>
    /// This toolkit's event chain. Exposed so a host that wants more than the call notification — the
    /// refusals and failures the wrapper now reports — can add a stage instead of being limited to the one
    /// delegate the old policy accepted.
    /// </summary>
    public AgentPipeline Pipeline => _pipeline ??= new AgentPipeline().Use(new CountingStage(this));

    /// <summary>
    /// The tool seam handed to every <see cref="TrackedAIFunction"/> this toolkit creates: one global call
    /// ceiling, and one place the calls are reported.
    /// <para>
    /// It registers no thread marshalling on purpose. The wrapped target is an arbitrary object rather
    /// than a UI-bound component, so there is no thread it must run on; a host that needs one can set
    /// <see cref="ToolPipeline.MarshalTo"/> before creating the tools.
    /// </para>
    /// </summary>
    public ToolPipeline Tools => _tools ??= CreateToolsPipeline();

    private ToolPipeline CreateToolsPipeline()
    {
        var pipeline = new ToolPipeline();
        PermissionGate.AttachTo(pipeline, (name, description) =>
            _confirmationHandler is null ? Task.FromResult(false) : _confirmationHandler(name, description));
        var permissionRefuse = pipeline.Refuse;
        pipeline.Refuse = invocation =>
        {
            if (MaxToolCalls.HasValue && _toolCallCount >= MaxToolCalls.Value)
                return new AgentToolError(
                    AgentToolErrorCodes.BudgetExhausted,
                    $"Tool call limit ({MaxToolCalls.Value}) exceeded. No further tool calls are allowed.");
            return permissionRefuse?.Invoke(invocation);
        };
        return pipeline;
    }


    // ────────────────────────── Context ──────────────────────────

    [Description("Gets the type name and [AgentContext] developer descriptions for this component.")]
    private string GetComponentInfo()
    {
        var type = _target.GetType();
        var contexts = AgentContextReader.GetContexts(type, _language, PermissionGate.Permissions);
        var obj = new VeloxJsonObject
        {
            ["type"] = type.FullName,
            ["descriptions"] = ToJsonArray(contexts),
        };
        return obj.ToJson();
    }

    // ────────────────────────── Properties ──────────────────────────

    [Description("Lists all public properties on the component with types, read/write status, and [AgentContext] descriptions.")]
    private string ListProperties()
    {
        var props = AgentPropertyAccessor.DiscoverProperties(_target, _language, includeValues: true, permissions: PermissionGate.Permissions);
        var arr = new VeloxJsonArray();
        foreach (var p in props)
        {
            var obj = new VeloxJsonObject
            {
                ["name"] = p.Name,
                ["type"] = p.PropertyType,
                ["canRead"] = p.CanRead,
                ["canWrite"] = p.CanWrite,
            };
            if (p.AgentDescriptions.Count > 0)
                obj["descriptions"] = ToJsonArray(p.AgentDescriptions);
            if (p.CurrentValue != null)
            {
                try { obj["value"] = VeloxJsonValue.From(p.CurrentValue); }
                catch { obj["value"] = p.CurrentValue.ToString(); }
            }
            arr.Add(obj);
        }
        return arr.ToJson();
    }

    [Description("Gets the current value of a named property.")]
    private string GetProperty(
        [Description("Property name.")] string propertyName)
    {
        var value = AgentPropertyAccessor.GetPropertyValue(_target, propertyName, PermissionGate.Permissions);
        if (value == null) return new VeloxJsonObject { ["status"] = "ok", ["value"] = VeloxJsonValue.Null }.ToJson();
        try
        {
            return new VeloxJsonObject { ["status"] = "ok", ["value"] = VeloxJsonValue.From(value) }.ToJson();
        }
        catch
        {
            return new VeloxJsonObject { ["status"] = "ok", ["value"] = value.ToString() }.ToJson();
        }
    }

    [Description("Sets a single property by name.")]
    private string SetProperty(
        [Description("Property name.")] string propertyName,
        [Description("Value to set (as JSON token).")] string jsonValue)
    {
        object? value = ParseJsonValue(jsonValue);
        var result = AgentPropertyAccessor.SetPropertyValue(_target, propertyName, value, PermissionGate.Permissions);
        if (!result.Success)
            throw new AgentToolException(AgentToolErrorCodes.Failed, result.Error ?? "Property could not be set.");
        return new VeloxJsonObject { ["status"] = "ok" }.ToJson();
    }

    [Description("Sets multiple properties at once from a JSON object. Rejected properties are skipped with an error.")]
    private string PatchProperties(
        [Description("JSON object with property names and values, e.g. '{\"Title\":\"New\",\"Count\":5}'.")] string jsonPatch)
    {
        VeloxJsonObject patch;
        try { patch = (VeloxJsonObject)VeloxJsonValue.Parse(jsonPatch); }
        catch (Exception ex)
        {
            throw new AgentToolException(AgentToolErrorCodes.InvalidArgument, $"Invalid JSON: {ex.Message}", null, ex);
        }

        var dict = new Dictionary<string, object?>();
        foreach (var kv in patch)
            dict[kv.Key] = kv.Value.IsNull ? null : JsonToClrValue(kv.Value);

        var results = AgentPropertyAccessor.SetProperties(_target, dict, _rejectedProperties, PermissionGate.Permissions);
        var successCount = results.Count(r => r.Success);
        var details = new VeloxJsonArray();
        foreach (var r in results)
            details.Add(new VeloxJsonObject { ["PropertyName"] = r.PropertyName, ["Success"] = r.Success, ["Error"] = r.Error });
        if (results.Count > 0 && successCount == 0)
            throw new AgentToolException(
                AgentToolErrorCodes.Failed,
                $"0/{results.Count} properties set.",
                new Dictionary<string, object?> { ["items"] = details });
        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["message"] = $"{successCount}/{results.Count} properties set.",
            ["details"] = details,
        }.ToJson();
    }

    // ────────────────────────── Commands ──────────────────────────

    [Description("Lists all ICommand properties on the component with parameter types and descriptions.")]
    private string ListCommands()
    {
        var cmds = AgentCommandDiscoverer.DiscoverCommands(_target, _language, PermissionGate.Permissions);
        var arr = new VeloxJsonArray();
        foreach (var c in cmds)
        {
            var obj = new VeloxJsonObject
            {
                ["name"] = c.Name,
                ["paramType"] = c.ParameterType,
                ["canExecute"] = c.CanExecute,
            };
            if (c.AgentDescriptions.Count > 0)
                obj["descriptions"] = ToJsonArray(c.AgentDescriptions);
            arr.Add(obj);
        }
        return arr.ToJson();
    }

    [Description("Executes a named ICommand on the component. Appends 'Command' suffix automatically if missing.")]
    private async Task<string> ExecuteCommand(
        [Description("Command name, e.g. 'Delete' or 'DeleteCommand'.")] string commandName,
        [Description("JSON parameter, or null.")] string? jsonParameter = null,
        CancellationToken cancellationToken = default)
    {
        await AgentCommandExecutor.ExecuteAsync(_target, commandName, jsonParameter, cancellationToken, PermissionGate.Permissions).ConfigureAwait(false);
        return new VeloxJsonObject { ["status"] = "ok" }.ToJson();
    }

    // ────────────────────────── Methods ──────────────────────────

    [Description("Lists all public methods on the component (excluding property accessors and object base methods).")]
    private string ListMethods()
    {
        var methods = AgentMethodInvoker.DiscoverMethods(_target, _language, permissions: PermissionGate.Permissions);
        var arr = new VeloxJsonArray();
        foreach (var m in methods)
        {
            var obj = new VeloxJsonObject
            {
                ["name"] = m.Name,
                ["returnType"] = m.ReturnType,
                ["params"] = ToJsonArray(m.Parameters.Select(p => $"{p.ParameterType} {p.Name}{(p.IsOptional ? "?" : "")}")),
            };
            if (m.AgentDescriptions.Count > 0)
                obj["descriptions"] = ToJsonArray(m.AgentDescriptions);
            arr.Add(obj);
        }
        return arr.ToJson();
    }

    [Description("Invokes a named public method on the component with the given JSON arguments array.")]
    private string InvokeMethod(
        [Description("Method name.")] string methodName,
        [Description("JSON array of arguments, e.g. '[42, \"hello\"]'. Use '[]' for no arguments.")] string jsonArgs = "[]")
    {
        object?[] args;
        try
        {
            var arr = (VeloxJsonArray)VeloxJsonValue.Parse(jsonArgs);
            args = [.. arr.Select(t => t.IsNull ? null : JsonToClrValue(t))];
        }
        catch (Exception ex)
        {
            throw new AgentToolException(AgentToolErrorCodes.InvalidArgument, $"Invalid args JSON: {ex.Message}", null, ex);
        }

        var result = AgentMethodInvoker.Invoke(_target, methodName, PermissionGate.Permissions, args);
        if (!result.Success)
            throw new AgentToolException(AgentToolErrorCodes.Failed, result.Error ?? "Method invocation failed.");

        try
        {
            return new VeloxJsonObject { ["status"] = "ok", ["returnValue"] = VeloxJsonValue.From(result.ReturnValue) }.ToJson();
        }
        catch
        {
            return new VeloxJsonObject { ["status"] = "ok", ["returnValue"] = result.ReturnValue?.ToString() }.ToJson();
        }
    }

    // ────────────────────────── Type Resolution ──────────────────────────

    [Description("Resolves a .NET type by its fully-qualified name from the compiled agent context tree, which is a closed world: a type nothing in the tree names does not resolve. Returns type info.")]
    private string ResolveType(
        [Description("Fully-qualified type name.")] string fullTypeName)
    {
        var type = AgentTypeResolver.ResolveType(fullTypeName);
        if (type == null)
            throw new AgentToolException(AgentToolErrorCodes.NotFound, $"Type '{fullTypeName}' not found.");

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["fullName"] = type.FullName,
            ["kind"] = type.IsEnum ? "enum" : type.IsInterface ? "interface" : type.IsValueType ? "struct" : "class",
            ["baseType"] = type.BaseType?.FullName,
        }.ToJson();
    }

    // ────────────────────────── Helpers ──────────────────────────

    private static object? ParseJsonValue(string jsonValue)
    {
        try
        {
            var token = VeloxJsonValue.Parse(jsonValue);
            return token.IsNull ? null : JsonToClrValue(token);
        }
        catch
        {
            return jsonValue; // fallback: treat as raw string
        }
    }

    /// <summary>
    /// Turns a parsed JSON node into the loosely typed value the property accessor converts from: a scalar
    /// comes back as its text, which is what every conversion the accessor performs reads, and a container is
    /// handed over as the tree itself.
    /// </summary>
    private static object? JsonToClrValue(VeloxJsonValue value)
        => value is VeloxJsonScalar scalar ? (object?)scalar.Text : value;

    /// <summary>Builds a JSON array of strings.</summary>
    private static VeloxJsonArray ToJsonArray(IEnumerable<string> items)
    {
        var array = new VeloxJsonArray();
        foreach (var item in items) array.Add(VeloxJsonValue.From(item));
        return array;
    }
}


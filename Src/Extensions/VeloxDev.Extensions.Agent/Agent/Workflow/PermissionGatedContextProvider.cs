using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;

namespace VeloxDev.AI.Workflow;

/// <summary>
/// Wraps a framework-native capability provider so every tool it contributes is subject to the workflow
/// scope's permission policy like every other VeloxDev AI tool surface.
/// </summary>
internal sealed class PermissionGatedContextProvider : AIContextProvider
{
    private readonly AIContextProvider _inner;
    private readonly WorkflowAgentScope _scope;

    public PermissionGatedContextProvider(AIContextProvider inner, WorkflowAgentScope scope)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
    }

    public override IReadOnlyList<string> StateKeys => _inner.StateKeys;

    internal AIContextProvider Inner => _inner;

    protected override async ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context, CancellationToken cancellationToken)
    {
#pragma warning disable MAAI001
        var isolated = new InvokingContext(context.Agent, context.Session, new AIContext());
#pragma warning restore MAAI001
        var inner = await _inner.InvokingAsync(isolated, cancellationToken).ConfigureAwait(false);
        if (inner.Tools is null)
            return new AIContext { Instructions = inner.Instructions, Messages = inner.Messages };

        var tools = inner.Tools.Select(tool =>
        {
            if (tool is not AIFunction function) return tool;
            return (AITool)new PermissionGatedAIFunction(function, _scope, new AgentToolDescriptor
            {
                Name = function.Name,
                Source = new AgentToolSource(AgentToolSourceKind.Framework),
                RequiredPermissions = PermissionFor(function.Name),
                BudgetBucket = AgentToolBudgetBucket.None,
                TakesTreeGate = false,
                IgnoreToolSwitch = true,
                IgnoreCategoryFilter = true,
            });
        }).ToArray();

        return new AIContext
        {
            Instructions = inner.Instructions,
            Messages = inner.Messages,
            Tools = tools,
        };
    }

    protected override ValueTask InvokedCoreAsync(InvokedContext context, CancellationToken cancellationToken)
        => _inner.InvokedAsync(context, cancellationToken);

    private static AgentPermissions PermissionFor(string name)
        => name switch
        {
            "todos_get_remaining" or "todos_get_all" or "mode_get" => AgentPermissions.Observe,
            _ => AgentPermissions.Configure,
        };
}

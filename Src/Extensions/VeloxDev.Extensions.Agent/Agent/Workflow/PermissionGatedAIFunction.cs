using Microsoft.Extensions.AI;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.Serialization;

namespace VeloxDev.AI.Workflow;

/// <summary>A model-visible function gated by the workflow scope's permission policy.</summary>
internal sealed class PermissionGatedAIFunction(
    AIFunction inner,
    WorkflowAgentScope scope,
    AgentToolDescriptor descriptor) : DelegatingAIFunction(inner)
{
    protected override ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
        => PipelineDispatch.RunOnContextAsync(
            scope.UIContext, cancellationToken,
            () => InvokeCoreInnerAsync(arguments, cancellationToken));

    private async ValueTask<object?> InvokeCoreInnerAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var error = await scope.CheckPermissionAsync(new ToolInvocation(descriptor, arguments), cancellationToken);
        if (error is not null)
        {
            return new VeloxJsonObject
            {
                ["status"] = "error",
                ["code"] = error.Code,
                ["message"] = error.Message,
            }.ToJson();
        }
        return await base.InvokeCoreAsync(arguments, cancellationToken);
    }
}

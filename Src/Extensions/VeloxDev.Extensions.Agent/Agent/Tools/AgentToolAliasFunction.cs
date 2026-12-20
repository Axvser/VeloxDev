using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Tools;

/// <summary>Exposes an existing function under its canonical model-visible name.</summary>
internal sealed class AgentToolAliasFunction(AIFunction inner, string canonicalName) : DelegatingAIFunction(inner)
{
    public override string Name => canonicalName;

    protected override ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
        => base.InvokeCoreAsync(arguments, cancellationToken);
}

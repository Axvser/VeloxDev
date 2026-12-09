using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

// 把 graph scope 的 IAgentUserContextProvider 片段并入每次 invocation。
internal sealed class UserContextAgentProvider : AIContextProvider
{
    private readonly IReadOnlyList<IAgentUserContextProvider> _providers;
    private readonly AgentSessionRouter _router;
    private readonly string[] _stateKeys;

    internal UserContextAgentProvider(ITreeComponent tree, AgentSessionRouter router)
    {
        _providers = AgentServiceLookup.All<IAgentUserContextProvider>(tree);
        _router = router;
        _stateKeys = [$"{nameof(UserContextAgentProvider)}:{Guid.NewGuid():N}"];
    }

    public override IReadOnlyList<string> StateKeys => _stateKeys;

    protected override async ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context, CancellationToken cancellationToken)
    {
        if (_providers.Count == 0) return new AIContext();

        var builder = new StringBuilder();
        foreach (var provider in _providers)
        {
            try
            {
                if (await provider.GetContextAsync(_router.Current, cancellationToken).ConfigureAwait(false) is not { Length: > 0 } text)
                    continue;

                builder.AppendLine(text);
            }
            catch
            {
                // User context is optional.
            }
        }

        return builder.Length == 0
            ? new AIContext()
            : new AIContext { Instructions = builder.ToString() };
    }
}

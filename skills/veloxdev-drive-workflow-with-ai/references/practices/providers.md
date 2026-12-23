# Framework-native providers

The capabilities below are the Agent Framework's own, attached through the scope rather than reimplemented.

| Method | What it adds |
|---|---|
| `SetTodoTracking(options?)` | the model's `todos_*` plan, so a long task keeps its place. Exposed as `scope.Todo` (a `TodoProvider`) for a host UI. |
| `SetAgentModes(options)` | `mode_get` / `mode_set`, with the modes and starting mode the host supplies. Exposed as `scope.AgentMode` (an `AgentModeProvider`). |
| `SetContextCompaction(maxContextWindowTokens, maxOutputTokens)` | old tool results summarised and old turns dropped as the window fills — pass the model's real numbers. |
| `SetContextProvider(factory)` | a provider of your own, appended after the framework-native ones. The factory receives the scope. |

```csharp
using Microsoft.Agents.AI;
using VeloxDev.AI.Workflow;

scope.SetTodoTracking();
scope.SetAgentModes(new AgentModeProviderOptions
{
    Modes =
    [
        new AgentModeProviderOptions.AgentMode("build", "You change the workflow."),
        new AgentModeProviderOptions.AgentMode("plan", "You inspect only; describe changes without making them."),
    ],
    DefaultMode = "build",
});
scope.SetContextCompaction(maxContextWindowTokens: 128_000, maxOutputTokens: 8_192);
```

⚙ **Their tools are not tracked.** They neither read nor write the tree, so no budget accounting or dirty marking applies; `PermissionGatedAIFunction` gates them through the scope's permission policy and marshals each call onto the host `SynchronizationContext`. `todos_get_remaining`, `todos_get_all` and `mode_get` require `Observe`; the other framework-native todo and mode tools require `Configure`.

⚙ **`SetContextProvider` contributes prompt text or tools of your own.** It registers a factory; `scope.CreateContextProviders()` invokes it after the framework-native providers and includes the resulting provider in `ChatClientAgentOptions.AIContextProviders`. Do not attach the same provider a second time; the framework unions tool lists without deduplicating. Contribute only tool names the scope does not already provide.

⚙ **Provider tools survive the per-request tool refresh.** With `CreateAgent` / `SetAgentSession` installed, `WorkflowAgentScope.RefreshRunContext` runs before each model request and replaces only the tool names owned by the workflow scope's registry; tools contributed by todo/mode, host `SetContextProvider` factories and other providers stay in `ChatOptions.Tools`. If a host provider contributes a name the scope owns, the scope's tool wins.

⚙ **The todo and agent-mode providers are ordered after the context sources** (skills, MCP, sub-agents) and before host factories; graph-scope `IAgentContextProviderFactory` and `IAgentUserContextProvider` contributions follow the host factories. The prompt reads "context first, instructions after" regardless of the order the host attached things.

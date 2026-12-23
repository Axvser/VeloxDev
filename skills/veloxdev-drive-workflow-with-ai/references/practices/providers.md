# Framework-native providers

The capabilities below are the Agent Framework's own, attached through the scope rather than reimplemented.

| Method | What it adds |
|---|---|
| `SetTodoTracking(options?)` | the model's `todos_*` plan, so a long task keeps its place. Exposed as `scope.Todo` (a `TodoProvider`) for a host UI. |
| `SetAgentModes(options)` | `mode_get` / `mode_set`, with the modes and starting mode the host supplies. Exposed as `scope.AgentMode` (an `AgentModeProvider`). |
| `SetContextCompaction(maxContextWindowTokens, maxOutputTokens)` | old tool results summarised and old turns dropped as the window fills — pass the model's real numbers. |
| `SetContextProvider(factory)` | a provider of your own, appended after the framework-native ones. The factory receives the scope. |

⚙ **Their tools are not tracked.** They neither read nor write the tree, so no budget accounting or dirty marking applies; `PermissionGatedAIFunction` gates them through the scope's permission policy and marshals each call onto the host `SynchronizationContext`.

⚙ **`SetContextProvider` contributes prompt text or tools of your own.** Pass the result to `ChatClientAgentOptions.AIContextProviders` alongside `scope.CreateContextProviders()`; the framework chains the providers so each sees the context built by the previous one. Contribute only tool names the scope does not already provide; the framework unions tool lists without deduplicating.

⚙ **Provider tools survive the per-request tool refresh.** With `CreateAgent` / `SetAgentSession` installed, `WorkflowAgentScope.RefreshRunContext` runs before each model request and replaces only the tool names owned by the workflow scope's registry; tools contributed by todo/mode, host `SetContextProvider` factories and other providers stay in `ChatOptions.Tools`. If a host provider contributes a name the scope owns, the scope's tool wins.

⚙ **The todo and agent-mode providers are ordered after the context sources** (skills, MCP, sub-agents) and before host factories, so the prompt reads "context first, instructions after" regardless of the order the host attached things.

# Pitfalls — wiring

Failures the repository has actually hit. Each entry names the symptom, the rule it violates, and the fix. The correct rules are in [wiring-and-policy.md](../practices/wiring-and-policy.md).

## Tool calls touch the graph from a background thread

**Symptom:** an `InvalidOperationException` about the wrong thread, a dispatcher exception, or an intermittent graph corruption.

**Cause:** the tree and scope were created off the UI thread without a captured context, or `SetSynchronizationContext` was called off the UI thread.

**Fix:** create the tree and scope on the UI thread so the install/construction context is captured, or call `SetSynchronizationContext(SynchronizationContext.Current)` on the UI thread before the agent runs. Keep `ConfigureAwait(false)` out of tool bodies and their helpers; the wrapper, its gates and the workflow pipeline resume on the context after each await.

## A tool appears twice in the prompt

**Symptom:** the model calls one tool and the host sees two identical entries, or token usage is higher than expected.

**Cause:** the tool was offered through both `ChatOptions.Tools` and a context provider (the framework unions lists without deduplicating), or a subsystem's tools were registered manually even though the workflow provider already contributes them from the shared registry.

**Fix:** let the workflow provider be the single source. Remove the tool from `ChatOptions.Tools`; remove manual registration of MCP / skill / sub-agent tools.

## The agent cannot reach later registrations

**Symptom:** a tool added after the agent was built never appears, or a skill switched off still contributes.

**Cause:** the host used `ProvideTools()` (a one-shot snapshot) or built the agent with `ChatOptions.Tools` instead of `CreateContextProviders()`.

**Fix:** attach `scope.CreateContextProviders()` and build through `scope.CreateAgent(...)` so the provider re-renders per invocation and the per-model-request refresh is installed. Keep `ProvideTools()` for a host that builds the agent by hand and accepts the snapshot.

## The prompt is stale after a configuration change

**Symptom:** the model still describes an old permission set, an old tool list or an old skill set.

**Cause:** the host did not attach `scope.CreateContextProviders()`, so dynamic instructions (selection, output language, custom-tool prompt, authorized permissions) and subsystem provider text never reach the model.

**Fix:** build the agent with `CreateContextProviders()`. `ProvideProgressiveContextPrompt()` is static architecture rules only; it never changes after a runtime configuration change. If you build the agent by hand, call the providers' build methods or rebuild the agent inputs yourself.

## Two providers built from one scope are rejected

**Symptom:** agent construction throws because two providers share a session-state key.

**Cause:** `CreateContextProvider()` was called twice for one scope.

**Fix:** build one provider per scope and share the scope, not the provider.

## A structural tool call leaves no undo entry

**Symptom:** the Agent changed the graph, but `UndoCommand` skips it.

**Cause:** the tool reached a custom code path or a direct write instead of the library's command. Some tools are runtime state by design (move/resize, direct patches, slot-channel writes).

**Fix:** confirm the tool is the built-in one; for your own tools, call the generated commands or `Submit`. Check the classification in [tools.md](../practices/tools.md).

## The Agent uses a node index that now points at another node

**Symptom:** a tool acts on the wrong node after a create/delete or a selector change.

**Cause:** node indices shift; a selector change rebuilds a slot enumerator's slots.

**Fix:** prefer `GetFullTopology`, `ResolveSlotId`, `ConnectByProperty` and the `…ById` tools. Resolve an index immediately before use; do not store one across mutations.

Skill-specific failures — a skill not discovered, a skill or sub-agent missing — are in [skills-and-subagents.md](skills-and-subagents.md).

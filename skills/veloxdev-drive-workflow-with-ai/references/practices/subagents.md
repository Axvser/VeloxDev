# Sub-agents

`SetSubAgents(scope)` attaches the sub-agent subsystem. The model gains `SpawnSubAgent`, `WaitSubAgents`, `GetSubAgentResult`, `ListSubAgents` and `CancelSubAgent`, and uses them to dispatch background children, then collect their reports.

```csharp
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;

var subAgents = SubAgentScope.ForClient(chatClient)   // chatClient: IChatClient; the host owns it
    .SetSubAgentDepth(3);                            // bound the tree depth; the budget alone only terminates it
scope.SetSubAgents(subAgents);
```

`SubAgentScope` can also be built with `FromFactory(ISubAgentAgentFactory)`, `FromServices(tree)` (a graph-scope `ISubAgentAgentFactory`), `ForClientFactory(model => client, instructions?)` for model selection, or the constructors taking `Func<WorkflowAgentScope, AIAgent>` / `Func<WorkflowAgentScope, string?, AIAgent>`. `scope.SetSubAgents()` with no argument uses the graph-scope factory. `SetSpawnBudget(int)` (default 64) sets the fallback allowance used when the parent sets no `MaxToolCalls`.

## The five tools

| Tool | Parameters | Effect |
|---|---|---|
| `SpawnSubAgent` | `task` (required), `name?`, `allowedTools?`, `allowedSkills?`, `allowedMcpServers?`, `maxToolCalls?`, `maxReadToolCalls?`, `maxWriteToolCalls?`, `allowNodeExecution?`, `allowedGenericCommands?`, `autoMarkDirty?` (accepted; graph marking is unconditional), `notes?`, `model?` | dispatches a background child and returns its id at once; unavailable requested capabilities are listed in `dropped` |
| `WaitSubAgents` | `ids?`, `timeoutMs?` (default 60000) | waits for the named children (all running children when omitted) and returns states and reports; each report in this response is truncated to 4000 characters |
| `GetSubAgentResult` | `id`, `maxChars?` (default 65536; `0` = no cap) | one child's state and full report |
| `ListSubAgents` | — | the children this agent dispatched, with state, depth, call count and a task preview |
| `CancelSubAgent` | `id` | stops a running child and reports it as `Cancelled` |

⚙ **A spawn can pick a model when the host registers more than one.** Use `SubAgentScope.ForClientFactory(model => model switch { "cheap" => cheapClient, null => defaultClient, _ => throw new ArgumentException(...) })`; `SpawnSubAgent` takes an optional `model` name and hands it to the factory unchanged. The library never validates model names — the factory's exception becomes the child's `Failed` row. The constructor whose factory receives `(scope, model)` is the escape hatch when the agent itself is built per model.

⚙ **The pair is dispatch-and-poll.** `SpawnSubAgent` returns at once, and the child runs on a background task while the host's UI thread stays free. The model collects the report with `WaitSubAgents` / `GetSubAgentResult`; the latter caps the report at 64 KiB by default (`maxChars`, 0 = no cap).

⚙ **The root scope owns the total async task queue.** `WorkflowAgentScope.AsyncTasks` is created on the root scope and shared by every child. Each child run is tracked in it until completion; a child's `RequestSelection` / `RequestConfirmation` (and permission confirmations) are enqueued into the same root queue, serialized one at a time, and awaited by the child. A root agent run waits for the queue to drain before completing, so the root turn stays active while any child task or forwarded interaction is unfinished.

## The grant

`allowedTools`, `allowedSkills` and `allowedMcpServers` each default to the parent's currently-enabled set; an empty array grants none. `allowNodeExecution` is opt-in on both sides and defaults to false; `allowedGenericCommands` defaults to none; `autoMarkDirty` is ignored (the child inherits graph marking). The grant is a **whitelist**, and a child is never shown a capability it does not hold. A request it cannot satisfy is reported in `dropped` with the wall named.

⚙ **Skills and MCP servers are handed down as narrowed views, not by name lists.** The child's `ListSkills` / `ListMcpServers` shows only what it was granted.

## The budget

⚙ **One ledger for the whole tree.** Every grant is strictly smaller than what remains, which is what makes any spawn depth terminate.

⚙ **`SetSubAgentDepth(n)` makes the tree usable.** Set both the budget and the depth; a single unlimited root is bounded only by the fallback `SpawnBudget` (default 64), not by the depth you intended.

⚙ **A child holds its own share.** A reset the child itself makes (`ResetToolCallLimit`) goes up through the tree and reaches the user, so a stuck child can reopen the budget; a parent's reset does not reach down into a child.

⚙ **Every granted child holds `ResetToolCallLimit`, even under an empty whitelist.** The tool is exempt from every tool switch, and the grant report includes it for that reason — "an empty whitelist" means no workflow tools beyond the budget escape hatch.

⚙ **The interaction configuration is inherited** — the whole permission policy (permissions, rules, judge) and the two handlers — so `RequestSelection` / `RequestConfirmation` exist on the child rather than being listed and unreachable.

## The status model

`SubAgentScope.Children` is the bindable roster of `SubAgentStatusViewModel` rows (depth, state, result); `SubAgentScope.Snapshot` is the immutable copy republished on the roster's thread. Read `Children` from the UI and `Snapshot` from the agent invocation thread or any other thread.

⚙ **`SubAgentScope` is `IAsyncDisposable`.** `await using` cancels every running child and awaits it, which makes disposal a boundary rather than a race with a host that is tearing its dispatcher down. A parent `WorkflowAgentScope.DisposeAsync` disposes attached sub-agents before MCP; neither disposes the workflow tree, which the host closes after the scope.

When a sub-agent cannot reach a capability, read [references/pitfalls/skills-and-subagents.md](../pitfalls/skills-and-subagents.md).

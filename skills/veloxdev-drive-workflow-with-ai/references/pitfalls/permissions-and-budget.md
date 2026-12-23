# Pitfalls — permissions and budget

Failures the repository has actually hit. Each entry names the symptom, the rule it violates, and the fix. The correct rules are in [wiring-and-policy.md](../practices/wiring-and-policy.md) and [tools.md](../practices/tools.md).

## A tool is refused and the reason is unclear

**Symptom:** a call comes back with a refusal string instead of a result.

**Cause:** the refusal can come from a hidden (`None`) requirement, a `Deny` rule, a missing permission bit, a judge, or a budget cap. Evaluation is: hidden `None` denied → `Deny`/`Ask`/`Allow` rule → required permission bits → optional DI judge → allow.

**Fix:** read the refusal text — it names the required permission or rule. Check `AgentConfigViewModel.Permissions`, `AgentConfigViewModel.PermissionRules`, the DI judge, and the three call caps in that order.

## A `Deny` rule seems to be ignored

**Symptom:** a tool runs although a `Deny` rule exists.

**Cause:** the rule's pattern does not match the call. Patterns match a tool name (`DeleteNode`, `Get*`), a permission group (`permission:Modify`), or a source (`source:mcp:*`). Source keys are `workflow`, `custom`, `skill`, `subagent`, `mcp:management`, `mcp:<server>` and `framework`.

**Fix:** match on the tool name or permission group, or point the rule at the tool's source.

## An `Ask` becomes a silent denial

**Symptom:** a call is refused with no prompt.

**Cause:** a permission rule says `Ask` and no confirmation handler is registered. An unanswerable prompt denies.

**Fix:** register `SetConfirmationHandler`; or add an `Allow` rule for that call; or grant the missing permission bit.

## The model believes execution is enabled but the tool refuses

**Symptom:** the model calls `ExecuteNode` and gets `disabled by host policy`.

**Cause:** `Config.AllowNodeExecution` defaults to false. The tool is registered but the body gate refuses.

**Fix:** set `scope.Config.AllowNodeExecution = true` when the host permits running node code. The refusal is the intended confirmation that the gate is wired.

## A read-only tool is charged to the write budget

**Symptom:** `MaxWriteToolCalls` is exhausted by queries.

**Cause:** the tool's descriptor uses `BudgetBucket.Write`. `Analytics` is a separate category flag; a query-only custom tool must be registered with `SetQueryTools` to get `BudgetBucket.Read`.

**Fix:** name `Analytics` alongside `Query` when filtering; register read-only customs with `SetQueryTools`. `GetCompiledRunStatus` is read-budgeted; `ClearFinishedRuns` is an execute/write tool.

## The budget is spent and the model stops

**Symptom:** every call returns a limit refusal.

**Cause:** a cap was reached. The model may not realise `ResetToolCallLimit` exists.

**Fix:** the refusal text points at `ResetToolCallLimit`; the tool asks the user through the confirmation handler and reopens the budget on agreement. With no confirmation handler, the reset cannot be granted.

## A judge throws and every call is denied

**Symptom:** calls fail with a denial after a judge was registered.

**Cause:** an exception from the judge is treated as a denial.

**Fix:** make the judge total — return a decision for every invocation — and log instead of throwing.

## A tool is offered but every call is refused

**Symptom:** the model sees a tool but calls return a permission refusal.

**Cause:** non-hidden tools are still offered when their permission bit is not granted.

**Fix:** grant the missing bit in `AgentConfigViewModel.Permissions` (persisted through `IAgentConfigStore`); an Agent that restricted itself can call `RestorePermissions` (with a confirmation handler).

## The session's shared allowance is exhausted before this scope's own

**Symptom:** a child scope refuses a call although its own cap has room.

**Cause:** the root ledger is shared across the tree and is asked before the per-scope cap.

**Fix:** reset the tree's budget through the user-facing `ResetToolCallLimit`, or raise the root cap. Per-scope caps cannot exceed the shared remainder.

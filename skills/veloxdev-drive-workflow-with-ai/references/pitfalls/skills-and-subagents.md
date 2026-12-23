# Pitfalls — skills and sub-agents

The correct rules are in [skills.md](../practices/skills.md) and [subagents.md](../practices/subagents.md).

## A disk skill is not discovered

**Symptom:** the skill is absent from `ListSkills`; no error in the host.

**Cause:** the root was not attached (`SetSkills(rootPath)` or a graph-scope `ISkillSource`), `Refresh()` was not called after the folder appeared, or the layout is neither `<root>/<name>/SKILL.md` nor a single `SKILL.md` in the root (the disk source scans the root and one level of child directories).

**Fix:** attach the root, use `<root>/<name>/SKILL.md` (or a root `SKILL.md`), call `scope.Skills.Refresh()`, then check `scope.Skills.Status.Skills` and `ErrorCount`.

## A malformed skill shows Error

**Symptom:** the skill row exists but `State == Error`, `IsActive == false`, and its text never reaches the prompt.

**Cause:** missing or unclosed `---` frontmatter, a missing `name` or `description`, a name that is not lowercase kebab-case or exceeds 64 characters, a description over 1024 characters, an unreadable `SKILL.md`, or a directory name that does not equal the frontmatter `name`.

**Fix:** correct the file; a malformed skill is reported on its row (`State == Error` and `Error`) and does not take the other skills down. Remember every skill starts enabled, so a broken file is excluded from the prompt because it is not ready, not because it is switched off.

## A skill stays active after the host turned it off

**Symptom:** the model still receives a skill's text after the host switched it off.

**Cause:** the host assigned `SkillStatusViewModel.IsEnabled = false` directly. Only `SkillScope.SetEnabled` / `Enable` / `Disable` (and the agent's `UnloadSkill`) advances `SkillScope.Version`, which invalidates the provider's cached render.

**Fix:** call `scope.Skills.Disable(name)` / `SetEnabled(name, false)`; do not rebuild the agent. The provider re-renders on the next turn when the scope version moves.

## `Refresh()` makes the prompt re-render every turn

**Symptom:** token usage or prompt build cost rises unexpectedly.

**Cause:** `Refresh()` always advances `SkillScope.Version`, invalidating the provider's render.

**Fix:** call `Refresh()` when a root's contents change, not per turn.

## A skill tool is refused

**Symptom:** `ListSkills` / `load_skill` are denied without a prompt.

**Cause:** a host rule rejects the skill tool, or the required permission bit is not granted. `ListSkills` / `read_skill_resource` require `Observe`; `load_skill` / `UnloadSkill` require `Configure`; all are read-budgeted with source `skill`.

**Fix:** check the host's `Deny` / `Ask` rules for `source:skill` or a matching skill tool name, and make sure the granted bits include `Observe` for listing/reading or `Configure` for loading/unloading.

## A sub-agent cannot reach a skill or MCP server

**Symptom:** the child's `ListSkills` / `ListMcpServers` is empty, or a request comes back in `dropped`.

**Cause:** the grant omitted the capability. `allowedSkills` / `allowedMcpServers` default to the parent's currently-enabled set; an empty array grants none. Skills and servers are handed down as narrowed views.

**Fix:** pass the capability in the spawn request, or omit the grant to inherit the parent's set. Read `dropped` for the wall that refused it.

## A sub-agent tree never terminates

**Symptom:** children keep spawning.

**Cause:** the budget alone terminates the tree slowly, and an unlimited root is bounded only by the fallback `SpawnBudget`.

**Fix:** set `SetSubAgentDepth(n)` in addition to the budget. Every grant is strictly smaller than what remains.

## A stuck child cannot reopen its budget

**Symptom:** the child keeps refusing calls.

**Cause:** a parent's `ResetToolCallLimit` does not reach down into a child; only the child's own reset travels up.

**Fix:** let the child call `ResetToolCallLimit`, which reaches the user through the tree; or spawn it with a larger share.

## Two skill providers reject agent construction

The cause is the general one: one scope produced two providers sharing a session-state key. See [wiring.md](wiring.md#two-providers-built-from-one-scope-are-rejected).

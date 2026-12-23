# Skills

`SetSkills(rootPath)` puts host skills under dynamic management: every skill folder found under `rootPath`, plus any `ISkillSource` registered in the tree's graph scope. Each becomes a bindable row in `scope.Skills.Status.Skills` that the host **and the agent** can switch on and off, and the change reaches the model on the next turn. The library ships no built-in skill corpus. Standalone `SkillScope` gates its provider tools through `PermissionGate` (`Observe` for listing/reading, `Configure` for loading/unloading).

```csharp
scope.SetSkills("skills");    // relative paths resolve against AppContext.BaseDirectory
```

Also available: `scope.SetSkills()` to attach only graph-scope `ISkillSource` instances, and `scope.SetSkills(SkillScope)` to share an existing scope.

That is the whole wiring: in a workflow scope the workflow provider contributes the skill tools from the shared registry, and the skill provider contributes the enabled skill text and advertisement. A standalone `SkillScope` provider contributes both the text and the skill tools itself.

## The skill tools

| Tool | Effect |
|---|---|
| `ListSkills` | every discovered skill with its source kind (`Embedded` / `File`), state, enabled flag, bundled resource paths and error |
| `load_skill` | reads a skill's full text and switches it on |
| `UnloadSkill` | switches a skill off without unloading or rediscovering |
| `read_skill_resource` | reads one resource under the skill's `references/` tree |

⚙ **Skill tools are `Observe` (`ListSkills`, `read_skill_resource`) or `Configure` (`load_skill`, `UnloadSkill`), all `BudgetBucket = Read` with source `skill`.** They are charged to `MaxReadToolCalls` and match `source:skill` / `permission:` rules; dirty marking is still unconditional for executed calls. The descriptor comes from `SkillAgentToolkit.BuildRegistrations`, so it holds whether the workflow provider or a standalone skill provider contributes them.

## Host-side switches

```csharp
using VeloxDev.AI;
using VeloxDev.AI.Skills;

var rows = scope.Skills.Status.Skills;               // bindable SkillStatusViewModel rows
scope.Skills.Enable("smart-layout");                 // or Disable(name) / SetEnabled(name, enabled)
scope.Skills.SetPromptLanguage(AgentLanguages.English);
scope.Skills.Refresh();                              // rediscover after a root's contents change
```

Switch a skill through `SkillScope.Enable` / `Disable` / `SetEnabled` or the agent's `load_skill` / `UnloadSkill`. Assigning `SkillStatusViewModel.IsEnabled` directly does not advance `SkillScope.Version`, so a cached provider render keeps serving the old state. The standalone `SkillScope.PermissionGate` is an `AgentPermissionGate`; set `PermissionGate.Config.Permissions` / `PermissionRules` to restrict its tools, and `SetConfirmationHandler` to answer `Ask`.

## The provider

A skill provider's render is keyed on the scope's version *and* its prompt language. Mutating `scope.Config.PromptLanguage` propagates to the attached `SkillScope` and advances the scope version. A standalone host sets it with `SkillScope.SetPromptLanguage`.

A standalone skill host needs no workflow tree:

```csharp
using VeloxDev.AI;
using VeloxDev.AI.Skills;

var skills = new SkillScope().SetSkillRoot("skills");
skills.Refresh();
var agent = chatClient.AsAIAgent([skills.CreateContextProvider()]);
```

## Two injection shapes

| Source kind | What the model sees |
|---|---|
| `SkillSourceKind.Embedded` (host-supplied source) | Prompt text: when enabled, the body is injected **in full**. |
| `SkillSourceKind.File` (disk root) | The Agent Skills convention: only `name` and `description` are advertised; the body arrives through `load_skill`. |

⚙ **The skill provider owns its text.** `ProvideProgressiveContextPrompt()` emits only workflow architecture rules and never includes skill bodies, so attaching skills before or after building that string does not duplicate anything.

## The disk format

A disk skill is `<root>/<name>/SKILL.md` with `---` frontmatter carrying `name` and `description` — the Agent Skills layout. A single `SKILL.md` directly in the root is also accepted as one skill. The root directory need not exist when it is set; `Refresh()` discovers what is present.

- The directory name equals the frontmatter `name`.
- The name is lowercase kebab-case, at most 64 characters.
- The description is at most 1024 characters.
- A `references/` folder beside the `SKILL.md` ships extra documents, counted but not read until `read_skill_resource` asks for one. Resource paths are confined to the skill directory.

⚙ **A malformed skill is reported, not swallowed and not fatal.** It appears in the list with `State == Error`, an `Error` message, and `IsActive == false`, so one broken folder cannot take the others down or silently vanish. Check `scope.Skills.Status.ErrorCount`.

⚙ **All skills start enabled**, so adding a root never silently empties the prompt. `Refresh()` rediscovers and preserves the flags — call it when a root's contents changed; do not call it per turn, since it advances `SkillScope.Version` and invalidates the provider's render.

## The status model

`scope.Skills.Status` is a `SkillsViewModel`: the row list (`Skills`), `ActiveCount`, `ErrorCount`, and `Snapshot` — an immutable copy republished on the bound thread. Read `Skills` from the UI; read `Snapshot` from the agent invocation thread or any other thread.

When a skill does not appear or will not switch, read [references/pitfalls/skills-and-subagents.md](../pitfalls/skills-and-subagents.md).

# Skills

Skills this repository ships. The nine developer skills are for developers using the
library; `veloxdev-use-workflow-cli/` is an operator skill for the shipped terminal CLI/MCP server;
`veloxdev-install-skills/` installs or refreshes the skills themselves on any machine — from the CLI package or from GitHub.

## What these skills are for

The developer skills answer one question: **how do I write my own project's code against VeloxDev, and write it the way the library intends?**

The operator skill answers a different one: **how do I drive a workflow that is already running, through the packaged CLI and its MCP tools, without writing C#.**

In every skill:

- **the API is used as it is meant to be used** — the rules that decide whether the code works at all, rather than an inventory of what exists;
- **customization happens at the intended seam** — where each extension point is, and the shortcut to avoid;
- **the skill alone is enough** — an agent that knows nothing about VeloxDev source can still use the complete feature: every package ID, install command, namespace, type, member, required parameter, setup step and minimal runnable example lives in the skill. References to `Src/`, `Examples/` and `Src/Test/` are optional reading only.
- **every sentence earns its place** — the general principle is "if in doubt, leave it out": delete a sentence when the reader would not make a different mistake without it. The eleven verbosity types are forbidden — causal explanation, history, copies, tautology, preaching/setup, rhetorical emphasis, count reports, cross-file duplication, stale claims, future speculation and maintenance suggestions. Current facts, `file: symbol` anchors and measured behaviour numbers (with their conditions) stay.

They are written for a developer consuming the published packages, not for someone maintaining the repository itself. A skill's normal path requires no repository sources; `Src/`, `Examples/` and `Src/Test/` do not exist in a skills-only install, so those references are optional reading.

The `veloxdev-create-workflow` skill's default canvas is the **whole item-template suite** — all seven roles, including the decorator (floating rulers) and the minimap. Its generated node view is the elastic `Viewbox`/layout-only container; extend that container rather than replacing it with a fixed or clipped layout. The file shape is platform-specific — most packs emit markup plus a thin code-behind, while Jalium emits one C# view class per item — so do not read the pack's file layout as a cross-platform contract.

**WinForms XAML UI is documented by Easel, a companion skill.** The full Easel runtime guide — controls,
layout, resources/styles/templates, bindings, themes, visuals, 3D and the animation contract — ships with Easel
as the `easel-build-winforms-xaml-ui` skill (a companion, distributed with Easel; in a source checkout:
`SubRepos/Easel/skills/easel-build-winforms-xaml-ui/SKILL.md`).
The VeloxDev workflow/animation WinForms pages keep the workflow-specific surface (attached behaviors,
node/slot/link templates, `ViewPool`, connection previews, Easel's own animation contract) and carry the project
setup the workflow surface needs, so the workflow path does not require the companion skill to compile.

Fetch the companion skill with the install script against Easel's own skills tree:
`python3.11 fetch_skills.py --repo Axvser/Easel --subdir skills --dest ~/.veloxdev/easel-skills`.
The manifest is per destination, so a separate `--dest` keeps the Easel install and the VeloxDev install
managed independently.

## How a skill is organised

A skill has one `SKILL.md` and, when it needs depth, a `references/` directory with two sides:

```text
<skill-name>/
├─ SKILL.md
└─ references/
   ├─ practices/     # how to do it right — the normal path
   └─ pitfalls/      # symptom → cause → fix, for failures the repository has actually hit
```

⚙ **`practices/` is the normal path.** It states rules directly, as declarative sentences, and carries the code that demonstrates them. A practice document explains what an attached property, interface or extension point means; it does not narrate what the repository currently does.

⚙ **`pitfalls/` is the diagnostic path.** It records only failures that have actually occurred and whose consequences were severe. Each entry names the **symptom**, the rule it violates, and the fix. A violation with no observed consequence is not written down.

⚙ **The SKILL.md indexes both sides.** The normal reading path goes to `practices/`; a troubleshooting table goes to `pitfalls/` by symptom. An agent that has hit an error reads the pitfall file; an agent that is writing code reads the practice file.

⚙ **The normal path stays positive.** Rules say what to do. The wrong road lives in `pitfalls/`, so a reader following the practice does not have to filter out a catalogue of mistakes.

⚙ **No line-number citations.** A skill is self-contained outside this repository: it names types, members, files and commands, and it carries the guiding code. Line numbers rot when the source moves.

The nine developer skills are written as a set, and a few link into a sibling: `veloxdev-write-viewmodels` links to `veloxdev-create-workflow` and `veloxdev-drive-workflow-with-ai`; `veloxdev-create-workflow` links to `veloxdev-observe-workflow` and `veloxdev-drive-workflow-with-ai`; `veloxdev-observe-workflow` links to `veloxdev-create-workflow`; and `veloxdev-create-adapter` links to `veloxdev-create-workflow`, `veloxdev-create-animation`, `veloxdev-switch-themes` and `veloxdev-tick-loop`. A skill still works alone; only those cross-links go dead.

`veloxdev-use-workflow-cli` is a standalone operator skill: it covers obtaining, launching and operating the CLI, and drives the workflow through the tool surface. It does not require the developer skills; its cross-links to `veloxdev-drive-workflow-with-ai` and `veloxdev-create-workflow` are for the underlying tool semantics and API, and the CLI reference in the repository covers the same ground.

`veloxdev-install-skills` is a standalone bootstrap skill: it fetches every skill directory from the GitHub repository dynamically, so it needs neither a repository checkout nor a reference to the other skills. It is the one skill that is useful before the rest are installed.

The **directory name is the skill name** — it has to match the `name:` in the file's frontmatter.

A skill may ship a `references/` directory beside its `SKILL.md`. Those files are not loaded up front; the skill points at the one that fits the task, so a large subsystem can be documented without every session paying for it.

## What is here

| Skill | When it fires |
| --- | --- |
| `veloxdev-create-workflow` | Building a workflow editor — authoring Tree / Node / Slot / Link ViewModels, compiling and running a graph, arranging a graph, scaffolding all seven item-template views (floating rulers and minimap included), putting the canvas on screen on any of the seven supported GUIs, or customizing the item templates. Building an adapter for a GUI that has none is `veloxdev-create-adapter`. WinForms XAML UI itself is covered by the companion `easel-build-winforms-xaml-ui` skill (distributed with Easel; in a source checkout at `SubRepos/Easel/skills/easel-build-winforms-xaml-ui/SKILL.md`). |
| `veloxdev-drive-workflow-with-ai` | Letting an LLM inspect, build and run a workflow graph — the Workflow Agent tool surface, host policy gates and call budgets, `[AgentContext]` / `*.agentcontext.xml` documentation, switchable skills, MCP servers, and background sub-agents |
| `veloxdev-create-animation` | Writing VeloxDev interpolation animations — which adapter package to reference, the canonical declaration layout, static-reuse versus create-and-discard, the index forms, flow animations, and the transition half of an adapter for a GUI with no official one (the umbrella is `veloxdev-create-adapter`) |
| `veloxdev-create-adapter` | Designing or building a GUI adapter from `VeloxDev.Core` — surface metrics, scroll and viewport restore, slot layout, input routing, link hit testing, minimap and grid, the transition scheduler and theme switch, package and TFM layout, and the pitfalls that produce silent misalignment. Use when porting the workflow surface to a GUI the seven official adapters do not cover |
| `veloxdev-switch-themes` | Runtime themes that can animate when they change — declaring a theme, `[ThemeConfig]`, `InitializeTheme()`, and switching with `SetCurrent` / `Jump` / `Transition` |
| `veloxdev-add-aspects` | Wrapping behaviour around an existing member without editing it — `[AspectOriented]`, `Aop()`, and the before / instead-of / after hooks |
| `veloxdev-write-viewmodels` | Writing ViewModels with the source generators — `[VeloxProperty]`, `[VeloxCommand]`, collection hooks, and interop with CommunityToolkit / Prism / ReactiveUI / Caliburn |
| `veloxdev-tick-loop` | Putting a frame loop on any class — `[Tick]`, `InitializeTick()`, the `Awake` / `Start` / `Update` / `LateUpdate` / `FixedUpdate` hooks, channels, and `TickManager` |
| `veloxdev-observe-workflow` | Monitoring compiled workflow runs with `VeloxDev.Extensions.Telemetry` — OTLP metrics and traces, observer/error-sink/checkpoint composition, health snapshots, and the Collector/Prometheus/Alertmanager/Grafana reference stack |
| `veloxdev-use-workflow-cli` | Operating a VeloxDev task workspace through the one static MCP server — installing/configuring the tool, creating and importing tasks, the required `taskId` routing, inspection/editing/compile/run tools, save/close/delete lifecycle, isolated per-task workers, sandbox limits, and the `ICliPlugin` host-service contract inside a worker |
| `veloxdev-install-skills` | Installing or updating every skill in this directory from the public GitHub repository without cloning it — dynamic skill discovery, manifest-based update and stale-file cleanup, dry-run/check/JSON output, and tarball fallback when the GitHub tree API is unavailable |

## Dependency injection

`VeloxDev.Extensions.DependencyInjection` is the Microsoft DI integration for graph, run and compile scopes. Register once with `AddVeloxDev`, bind each tree with `tree.Services(provider)`, and create runs with `WorkflowRunContext.Create(tree)` so the run scope is a child of the graph scope and disposes with the context. Telemetry registers through the package’s own `AddVeloxTelemetry`; no extra DI package is needed. The registration surface, scope gating, run-context assembly, helper/binding locators, disposal and the container-free composition path live in [`veloxdev-create-workflow`](veloxdev-create-workflow/references/practices/dependency-injection.md).

`VeloxDev.Extensions.Execution` is covered by [`veloxdev-create-workflow`](veloxdev-create-workflow/references/practices/execution.md) for checkpoints and idempotent effects, and by [`model.md`](veloxdev-create-workflow/references/practices/model.md#serialization) for saving a compiled plan. `VeloxDev.Cli.Protocol` is covered by [`veloxdev-use-workflow-cli`](veloxdev-use-workflow-cli/references/practices/plugins.md) — the `ICliPlugin` host-service contract for terminal plugins.

## Skills with references

| Skill | Practices | Pitfalls |
| --- | --- | --- |
| `veloxdev-create-workflow` | model, canvas math, execution, general graphs, dependency injection, view layer, input, toolbox drop, node selection, templates, auto-layout, new adapter, `gui/<gui>` × 8 (seven platforms plus `winforms-xaml`) | model/connections, geometry/viewport, execution, view/input, templates |
| `veloxdev-drive-workflow-with-ai` | wiring/policy, tools, agent context, skills, MCP, sub-agents, framework providers, Agent layout, media, dashboard/streaming, pipelines/toolkit | wiring, permissions/budget, MCP, skills/sub-agents |
| `veloxdev-create-animation` | declarations, segments/effects, control/samplers, flow, adapter, winforms XAML | declarations, segments, samplers, flow, adapter |
| `veloxdev-create-adapter` | interfaces, pipelines, build and package | adapter |
| `veloxdev-switch-themes` | declaring, switching, converters/platforms | theme |
| `veloxdev-add-aspects` | marking/proxies, hooks | aspects |
| `veloxdev-tick-loop` | lifecycle, channels/manager | tick |
| `veloxdev-write-viewmodels` | properties, commands, interop/diagnostics | MVVM |
| `veloxdev-observe-workflow` | export/health, tracing, alerts | telemetry |
| `veloxdev-use-workflow-cli` | launch, tools, terminal, plugins | runtime |
| `veloxdev-install-skills` | standalone — no references | — |

## Keeping them accurate

- **A skill's code examples use real repository types.** If an example names a type, that type exists — otherwise a reader cannot go and look at it, and the example teaches a shape the library does not have.
- **…and the reader can compile them.** A type that lives only inside `Examples/` as `internal` is a real repository type but not one a consuming project can name. Show the *shape* the demo demonstrates, never the demo's own scaffolding class.
- **A convention claimed as the repository's is checked against `Examples/`.** "Every rule below is a convention this repository already follows" is a checkable claim.
- **A skill's file references are checked against the tree.** Demos get moved, deleted and renamed. `Examples/` is the most volatile part of the repository, so those references are the ones that rot first.
- **Code and commit history are the baseline, and the newer commit wins.** When a skill and the source disagree, the source as of the newest commit is the fact.

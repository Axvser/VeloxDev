# Contributing

## Prerequisites

- .NET 10 SDK. The solution builds against it; projects that target .NET Framework or an older .NET version need the matching reference packs or workloads.
- Git.
- Python 3.11 for the `DevTools/` verification scripts. Use `python3.11`; a bare `python` may be a launcher stub.

The framework-dependent CLI targets .NET 8 and rolls forward, so a host with .NET 10 runs it.

## Build

```powershell
dotnet build VeloxDev.slnx
```

Targeted builds are faster:

```powershell
dotnet build Src/Core/VeloxDev.Core/VeloxDev.Core.csproj
dotnet build Src/Cli/VeloxDev.Cli/VeloxDev.Cli.csproj
```

## Test

```powershell
dotnet test Src/Test/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj
dotnet test Src/Test/Unit/Cli/VeloxDev.Cli.Test/VeloxDev.Cli.Test.csproj
```

CI also runs the extension, headless adapter and industrial suites. Headed benchmarks need a desktop session.

## Where changes are made

Do not edit the main working tree directly. Use a differential copy outside the repository and merge it back under the repository lock. The procedure, lock scopes and copy registration are in [memory/specifications/parallel-workflow-specifications.md](memory/specifications/parallel-workflow-specifications.md); `DevTools/coord.py` implements the locks.

```powershell
$env:VELOXDEV_SESSION_ID = "your-session-id"
python3.11 DevTools/coord.py acquire --owner $env:VELOXDEV_SESSION_ID --scope module:<name>
```

Register temporary directories with `python3.11 DevTools/coord.py temp add` instead of creating unlisted ones.

## Specifications

Read the relevant manual before changing code. [AGENTS.md](AGENTS.md) indexes them. The ones most changes touch:

- [code-comment-specifications.md](memory/specifications/code-comment-specifications.md) — comments in `Src/`.
- [commit-message-specifications.md](memory/specifications/commit-message-specifications.md) — commit format.
- [memory-maintenance-specifications.md](memory/specifications/memory-maintenance-specifications.md) — module memory at task completion.
- [version-management-specifications.md](memory/specifications/version-management-specifications.md) — version bumps.
- [item-template-specifications.md](memory/specifications/item-template-specifications.md) — `Src/Templates/`.
- [layer-ownership-specifications.md](memory/specifications/layer-ownership-specifications.md) — where a feature belongs.

## Commit format

```text
[type][module] English subject line

[what] what changed
[why] why it had to change
[how] how it was done and where the evidence is
```

`type` is one of `config`, `feature`, `bugfix`, `refactor`, `perf`, `doc`, `test`, `chore` or `version`. The subject is English and the body is Chinese. Use one module tag per commit. Version bumps use `[version][repo]` in their own commit. See the commit-message manual for the full rules.

## Pull request checklist

- [ ] The change is in a differential copy or a fork branch, not directly on the main working tree.
- [ ] `dotnet build` and the relevant `dotnet test` runs pass.
- [ ] New behavior is covered by a test, or the pull request explains why it cannot be.
- [ ] Commits use `[type][module]` and the `[what]`/`[why]`/`[how]` body.
- [ ] Module memory in `memory/modules/` reflects the change.
- [ ] No secrets, tokens, certificates, private keys, customer data or local paths are committed.
- [ ] Documentation and relative links resolve.
- [ ] The working tree is clean and `pwsh DevTools/clean_workspace.ps1 -Check` passes.

## Secrets

Do not commit bearer tokens, `VELOXDEV_MCP_TOKEN` values, certificate passwords, PEM files, NuGet credentials or private feed URLs. If a secret reaches a commit, revoke it before rewriting history. Report vulnerabilities through [SECURITY.md](SECURITY.md), not a public pull request.

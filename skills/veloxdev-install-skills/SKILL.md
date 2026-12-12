---
name: veloxdev-install-skills
description: Install or update every VeloxDev skill from the public GitHub repository onto any machine without cloning it. Discovers the skills tree dynamically, downloads each skill directory, and maintains a manifest so later runs update, add and remove skills correctly. Use when an agent needs the latest VeloxDev skills on a machine, when bootstrapping skills from only the repository URL, or when refreshing an existing skills directory.
---

## Responsibility

Put the latest VeloxDev skills on a machine without a repository checkout. The
script talks to the GitHub API, downloads every skill directory, and records what
it manages so the next run can update, add or remove skills safely.

## Prerequisites

Python 3.7+ (standard library only). On Windows use `py -3` or `python`; on macOS and Linux use `python3`.

## Bootstrap without any skill installed

If this skill is not on disk yet, download only the script — no clone, no checkout:

```bash
curl -fsSL https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -o fetch_skills.py
python3 fetch_skills.py --dest /path/to/agent/skills
```

```powershell
Invoke-WebRequest https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -OutFile fetch_skills.py
py -3 fetch_skills.py --dest C:\path\to\agent\skills
```

The raw URL is the only bootstrap path. After the first run the skill directory
is present, so later updates go through the installed script.

## Run it

```bash
python3 scripts/fetch_skills.py --dest /path/to/agent/skills
```

On Windows:

```powershell
py -3 scripts\fetch_skills.py --dest C:\path\to\agent\skills
```

The default destination is `~/.veloxdev/skills`. Point `--dest` at the skills
root your agent already reads; the script creates it when missing. No `git clone`
and no repository checkout are required. Python 3.7+ standard library only.

## When the CLI is installed

`veloxdev skills install --dest <dir>` performs the same discovery, manifest and atomic-write flow without
Python, and reads the same `.veloxdev-skills.json`. Use it when the CLI is already installed; keep this script
for bootstrapping a machine that has no CLI, or for a companion repository.

## Fetching a companion skills tree

The same script fetches another repository's skills directory — for example the
Easel companion skill. Keep a separate `--dest`: the manifest records one
repository and subdirectory per destination, so a second repository written to
the same destination replaces the manifest instead of merging the two sets.

```bash
python3.11 fetch_skills.py --repo Axvser/Easel --subdir skills --dest ~/.veloxdev/easel-skills
```

## What it does

⚙ **Discovery is dynamic.** One GitHub tree API request lists the `--subdir`
tree. A skill is a directory directly under `--subdir` that contains `SKILL.md`;
its entire subtree is downloaded. The selector accepts a relative path with
exactly one `/` ending in `/SKILL.md`, so a nested directory with its own
`SKILL.md` is not a separate skill. A skill added or removed upstream is picked
up without editing this script.

⚙ **Downloads do not clone.** Files come from `raw.githubusercontent.com`. A
private repository uses the authenticated contents API instead. If the tree API
is unavailable, the script falls back to the repository tarball from
`codeload.github.com` and reads only the skills subdirectory.

⚙ **The manifest drives cleanup.** `<dest>/.veloxdev-skills.json` records the
repository, ref, tree or commit sha when available, and every managed file. A
later run removes only files that were in the old manifest and are no longer in
the repository. Files the script never downloaded are left untouched.

⚙ **Writes are atomic.** Each changed file is written to a temporary file in the
same directory and moved into place with `os.replace`. Unchanged files are not
rewritten.

## Options

| Option | Meaning |
| --- | --- |
| `--dest PATH` | Skills root to install into (default `~/.veloxdev/skills`). |
| `--repo OWNER/NAME` | Repository (default `Axvser/VeloxDev`). |
| `--ref REF` | Branch, tag or commit. Defaults to the repository's default branch. |
| `--subdir NAME` | Repository subdirectory (default `skills`). |
| `--dry-run` | Fetch and compare, write nothing. |
| `--check` | Fetch and compare, write nothing; exit `1` when the manifest or managed files differ from upstream. |
| `--json` | Print one JSON object instead of the human summary (schema below). |
| `--clean` / `--no-clean` | Remove stale managed files (default), or keep them. |
| `--timeout SECONDS` | Per-request timeout (default `30`). |

Set `GITHUB_TOKEN` in the environment to raise the API rate limit and to read a
private repository. The token is read only from the environment, never from the
command line.

## Rules that decide success

⚙ **Run it from the skill directory or by path.** The script may update itself
on a later run; the running interpreter has already loaded the old copy, so the
current run completes normally.

⚙ **`--check` is manifest-level, not a file-only drift test.** It compares the
destination and the manifest against the fetched tree: the upstream tree/commit
sha recorded in `.veloxdev-skills.json` changes on any upstream commit, so a
commit that leaves every file byte-identical still exits `1`. Exit `0` means the
destination and manifest match the fetched tree; exit `1` means changes are
pending.

⚙ **Any fetch failure exits `2`.** Errors are classified as `usage`, `auth`,
`io`, `tree`, `network`, `http`, `parse` or `validation`; the reason is printed
to stderr (or returned in the JSON error object).

⚙ **`--json` prints one object.** Success carries at least `ok` (`true`),
`skills`, `counts` (`skills`, `files`, `written`, `unchanged`, `removed`,
`stale`), `up_to_date`, `warnings` and `manifest` (`path`, `changed`). Failure is
`{ "ok": false, "kind": "...", "error": "..." }`.

⚙ **Do not edit `.veloxdev-skills.json` by hand.** It is the only record of which
files the script may remove. If it is corrupt or unreadable, the script exits `2`
and names the file: delete it and rerun. Existing files then count as unmanaged
and are kept, and the new manifest records only what the run downloads.

⚙ **A private repository needs `GITHUB_TOKEN`.** Without it the tree and tarball
requests return `404`, and the error names the missing token.

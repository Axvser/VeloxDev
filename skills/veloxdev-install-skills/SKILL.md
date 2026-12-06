---
name: veloxdev-install-skills
description: Install or update every VeloxDev skill from the public GitHub repository onto any machine without cloning it. Discovers the skills tree dynamically, downloads each skill directory, and maintains a manifest so later runs update, add and remove skills correctly. Use when an agent needs the latest VeloxDev skills on a machine, when bootstrapping skills from only the repository URL, or when refreshing an existing skills directory.
---

## Responsibility

Put the latest VeloxDev skills on a machine without a repository checkout. The
script talks to the GitHub API, downloads every skill directory, and records what
it manages so the next run can update, add or remove skills safely.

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
and no repository checkout are required. Python 3 standard library only.

## What it does

⚙ **Discovery is dynamic.** One GitHub tree API request lists the skills
subdirectory. Every directory that contains a `SKILL.md` is a skill, including
its entire subtree. A skill added or removed in the repository later is picked up
without editing this script.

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
| `--check` | Fetch and compare, write nothing; exit `1` when changes are pending. |
| `--json` | Print one JSON object instead of the human summary. |
| `--clean` / `--no-clean` | Remove stale managed files (default), or keep them. |
| `--timeout SECONDS` | Per-request timeout (default `30`). |

Set `GITHUB_TOKEN` in the environment to raise the API rate limit and to read a
private repository. The token is read only from the environment, never from the
command line.

## Rules that decide success

⚙ **Run it from the skill directory or by path.** The script may update itself
on a later run; the running interpreter has already loaded the old copy, so the
current run completes normally.

⚙ **`--check` is the drift test.** Exit `0` means the destination matches the
repository and the manifest; exit `1` means changes are pending. Network, HTTP,
parse and validation failures exit `2` with the reason.

⚙ **Do not edit `.veloxdev-skills.json` by hand.** It is the only record of which
files the script may remove. Deleting it makes the next run treat existing files
as unmanaged, so stale files are kept rather than removed.

⚙ **A private repository needs `GITHUB_TOKEN`.** Without it the tree and tarball
requests return `404`, and the error names the missing token.

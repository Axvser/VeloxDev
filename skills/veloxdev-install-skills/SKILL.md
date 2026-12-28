---
name: veloxdev-install-skills
description: Install or update every VeloxDev skill from the public GitHub repository onto any machine without cloning it. Discovers the skills tree dynamically, downloads each skill directory, and maintains a manifest so later runs update, add and remove skills correctly. Use when an agent needs the latest VeloxDev skills on a machine, when bootstrapping skills from only the repository URL, or when refreshing an existing skills directory.
---

## Responsibility

Put the latest VeloxDev skills on a machine without a repository checkout. The
script discovers every skill directory through the GitHub API, downloads its
files, and records what it manages in a manifest so later runs update, add and
remove only its own files.

## Prerequisites

Python 3.7+ (standard library only). On Windows use `py -3`; on macOS and Linux use `python3`.

## Bootstrap without any skill installed

Download only the script:

```bash
curl -fsSL https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -o fetch_skills.py
python3 fetch_skills.py --dest /path/to/agent/skills
```

```powershell
Invoke-WebRequest https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -OutFile fetch_skills.py
py -3 fetch_skills.py --dest C:\path\to\agent\skills
```

After the first run the skill directory exists; later updates run the installed script.

## Run it

```bash
python3 scripts/fetch_skills.py --dest /path/to/agent/skills
```

On Windows:

```powershell
py -3 scripts\fetch_skills.py --dest C:\path\to\agent\skills
```

The default destination is `~/.veloxdev/skills`. Point `--dest` at the skills
root your agent reads; the script creates it when missing.

## When the CLI is installed

`veloxdev skills install --dest <dir>` writes the skills bundled in the CLI package without Python and without
network access, and reads the same `.veloxdev-skills.json`; `veloxdev skills update --dest <dir>` is the same
command, and `veloxdev skills check --dest <dir>` exits `1` when changes are pending. Pass `--repo`, `--ref` or
`--subdir` to fetch another repository, branch or subdirectory from GitHub instead. New skills arrive with
`dotnet tool update --global VeloxDev.Cli`. Use the CLI when it is installed, and this script for bootstrapping
a machine with no CLI or for another repository.

## Fetching a companion skills tree

The same script fetches another repository's skills directory — for example the Easel companion skill. Keep a
separate `--dest`: the manifest records one repository and subdirectory per destination. Writing a second
repository to the same destination replaces the manifest with the new repository's files; the old files stay
on disk and are no longer managed.

```bash
python3 fetch_skills.py --repo Axvser/Easel --subdir skills --dest ~/.veloxdev/easel-skills
```

## What it does

⚙ **Discovery is dynamic.** One GitHub tree API request lists the `--subdir` tree. A skill is a directory
directly under `--subdir` that contains a top-level `SKILL.md`; its entire subtree is downloaded. A nested
directory with its own `SKILL.md` is not a separate skill.

⚙ **Downloads do not clone.** Files come from `raw.githubusercontent.com`. A private repository uses the
authenticated contents API instead. If the tree API is unavailable, the script falls back to the repository
tarball from `codeload.github.com` and reads only the skills subdirectory.

⚙ **The manifest drives cleanup.** `<dest>/.veloxdev-skills.json` records `schema`, `repo`, `ref`, `subdir`,
`tree`, `commit` when available, and every managed file path. A later run deletes only files in the old
manifest that are no longer upstream, when `repo` and `subdir` match and `--clean` is active (the default).
Files the script never managed are left untouched.

⚙ **Writes are atomic.** Each changed file is written to a temporary file in the same directory and moved
into place with `os.replace`. Unchanged files are not rewritten.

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
| `--clean` / `--no-clean` | Remove stale managed files (default), or keep them in the manifest. |
| `--timeout SECONDS` | Per-request timeout (default `30`). |
| `--help` | Print the option summary. |

Set `GITHUB_TOKEN` in the environment to raise the API rate limit and to read a
private repository. The token is read only from the environment, never from the
command line.

## Rules that decide success

⚙ **`--check` compares the manifest, not just file contents.** Any upstream commit changes the recorded
tree/commit sha, so a commit that leaves every file byte-identical still exits `1`. Exit `0` means the
destination and manifest match the fetched tree; exit `1` means changes are pending.

⚙ **Any fetch failure exits `2`.** Errors are classified as `usage`, `auth`, `io`, `tree`, `network`, `http`,
`parse` or `validation`; the reason is printed to stderr (or returned in the JSON error object).

⚙ **`--json` prints one object.** Success carries `ok` (`true`), `skills` (skill names), `files`
(`written`, `unchanged`, `removed`, `stale`), `counts` (`skills`, `files`, `written`, `unchanged`, `removed`,
`stale`), `up_to_date`, `warnings` and `manifest` (`path`, `changed`), plus `repo`, `ref`, `subdir`, `source`,
`tree`, `commit`, `destination`, `dry_run`, `check` and `clean`. Failure is
`{ "ok": false, "kind": "...", "error": "..." }`.

⚙ **Do not edit `.veloxdev-skills.json` by hand.** It is the only record of which files the script may
remove. If it is corrupt or unreadable, the script exits `2` and names the file: delete it and rerun. Existing
files are compared byte-for-byte and kept; the new manifest lists every file in the fetched tree.

⚙ **A private repository needs `GITHUB_TOKEN`.** Without it the requests return `404`, and the error names
the missing token.

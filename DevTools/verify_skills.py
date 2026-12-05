#!/usr/bin/env python3
"""
verify_skills.py

Gate skill changes before a push. Check the commits between the branch
upstream (or origin/<branch>) and the local tip:

  1. every commit that changes skills/** is the one [doc][skills] commit;
  2. that commit touches only skills/**;
  3. with a [version][repo] commit, skills is immediately before it and the
     version commit is last; without one, skills is the tip;
  4. the skills tree is internally consistent: frontmatter names match
     directories, relative links resolve, README lists every skill, references
     use practices/ and pitfalls/, and no old package IDs or line-number
     citations remain.

Rules live in memory/specifications/skill-maintenance-specifications.md.

Usage:
    python DevTools/verify_skills.py
    python DevTools/verify_skills.py --repo <path> --branch <branch>
    python DevTools/verify_skills.py --base origin/master

Exit codes:
    0  legal
    1  illegal
    2  environment or usage error
"""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import unquote

REPO_ROOT: Path | None = None
SKILL_SUBJECT = re.compile(r"^\[doc\]\[skills\]\s+\S")
VERSION_PREFIX = "[version][repo]"
OLD_PACKAGE = "VeloxDev.Core.Extension"
OLD_PACKAGE_VERSION = re.compile(r"\b(?:12|13)\.\d+\.\d+\b")
LINE_CITATION = re.compile(r"\.cs:\d+")


class GitError(RuntimeError):
    pass


@dataclass
class Commit:
    sha: str
    subject: str
    files: list[str]


def run_git(*args: str, check: bool = True) -> subprocess.CompletedProcess[str]:
    assert REPO_ROOT is not None
    result = subprocess.run(
        ["git", *args],
        cwd=REPO_ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if check and result.returncode != 0:
        detail = result.stderr.strip() or result.stdout.strip()
        raise GitError(f"git {' '.join(args)} failed: {detail}")
    return result


def discover_root() -> Path:
    result = subprocess.run(
        ["git", "rev-parse", "--show-toplevel"],
        cwd=Path.cwd(),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if result.returncode != 0:
        raise GitError("not inside a git worktree")
    return Path(result.stdout.strip())


def rev_parse(ref: str) -> str:
    return run_git("rev-parse", "--verify", f"{ref}^{{commit}}").stdout.strip()


def resolve_base(branch: str, explicit: str | None) -> tuple[str, str]:
    candidates: list[str] = []
    if explicit:
        candidates = [explicit]
    else:
        upstream = run_git(
            "rev-parse",
            "--abbrev-ref",
            "--symbolic-full-name",
            f"{branch}@{{upstream}}",
            check=False,
        )
        upstream_name = upstream.stdout.strip()
        if upstream.returncode == 0 and upstream_name and upstream_name != branch:
            candidates.append(upstream_name)
        candidates.append(f"origin/{branch}")

    for candidate in candidates:
        result = run_git("rev-parse", "--verify", f"{candidate}^{{commit}}", check=False)
        if result.returncode == 0:
            return candidate, result.stdout.strip()

    raise GitError(
        f"cannot find an unpushed baseline for {branch}; pass --base <ref> "
        f"(tried: {', '.join(candidates)})"
    )


def read_commit(sha: str) -> Commit:
    subject = run_git("show", "-s", "--format=%s", sha).stdout.rstrip("\n")
    files = [
        line.replace("\\", "/")
        for line in run_git(
            "diff-tree", "--no-commit-id", "--name-only", "-r", "--root", sha
        ).stdout.splitlines()
        if line.strip()
    ]
    return Commit(sha=sha, subject=subject, files=files)


def is_skill_path(path: str) -> bool:
    return path == "skills" or path.startswith("skills/")


def commit_range(branch: str, base_sha: str) -> list[Commit]:
    branch_sha = rev_parse(f"refs/heads/{branch}")
    shas = run_git("rev-list", "--reverse", f"{base_sha}..{branch_sha}").stdout.split()
    return [read_commit(sha) for sha in shas]


def check_commits(commits: list[Commit]) -> list[str]:
    problems: list[str] = []
    skill_commits = [c for c in commits if any(is_skill_path(f) for f in c.files)]
    version_commits = [c for c in commits if c.subject.startswith(VERSION_PREFIX)]

    if len(skill_commits) > 1:
        names = ", ".join(f"{c.sha[:8]} {c.subject}" for c in skill_commits)
        problems.append(
            "skills changed in more than one unpushed commit; squash them into one "
            f"[doc][skills] commit: {names}"
        )
    elif skill_commits:
        commit = skill_commits[0]
        if not SKILL_SUBJECT.match(commit.subject):
            problems.append(
                f"{commit.sha[:8]} changes skills/** but its subject is not "
                f"`[doc][skills] English subject`: {commit.subject}"
            )
        outside = [f for f in commit.files if not is_skill_path(f)]
        if outside:
            problems.append(
                f"{commit.sha[:8]} mixes skills with non-skills files: "
                + ", ".join(sorted(outside)[:8])
            )

        tip = commits[-1]
        if version_commits:
            if len(version_commits) > 1:
                problems.append("more than one [version][repo] commit in the unpushed range")
            if tip not in version_commits:
                problems.append(
                    "a [version][repo] commit exists but is not the last unpushed commit"
                )
            expected = commits[-2] if len(commits) >= 2 else None
            if expected is not commit:
                problems.append(
                    "the [doc][skills] commit must be immediately before the "
                    f"[version][repo] commit; expected {expected.sha[:8] if expected else 'none'}, "
                    f"found {commit.sha[:8]}"
                )
        elif skill_commits[0] is not tip:
            problems.append(
                "without a [version][repo] commit, the [doc][skills] commit must be "
                f"the last unpushed commit; found {commit.sha[:8]}, tip is {tip.sha[:8]}"
            )

    return problems


def markdown_files() -> list[Path]:
    root = REPO_ROOT
    assert root is not None
    return sorted((root / "skills").rglob("*.md"))


def check_frontmatter(path: Path, problems: list[str]) -> None:
    text = path.read_text(encoding="utf-8")
    match = re.search(r"^name:\s*(\S+)", text, re.MULTILINE)
    if not match:
        problems.append(f"{path.relative_to(REPO_ROOT)}: SKILL.md has no `name:`")
    elif match.group(1).strip() != path.parent.name:
        problems.append(
            f"{path.relative_to(REPO_ROOT)}: frontmatter name "
            f"`{match.group(1).strip()}` != directory `{path.parent.name}`"
        )


def check_links(path: Path, problems: list[str]) -> None:
    text = path.read_text(encoding="utf-8")
    rel = path.relative_to(REPO_ROOT)
    for match in re.finditer(r"\[[^\]]*\]\(([^)]+)\)", text):
        raw = match.group(1).strip()
        if raw.startswith(("http://", "https://", "#", "mailto:", "data:")):
            continue
        target = unquote(raw.split("#", 1)[0].split("?", 1)[0]).strip()
        if not target:
            continue
        if target.startswith("/"):
            resolved = (REPO_ROOT / target.lstrip("/")).resolve()
        else:
            resolved = (path.parent / target).resolve()
        if not resolved.exists():
            problems.append(f"{rel}: relative link does not resolve: {raw}")


def check_tree(problems: list[str]) -> None:
    root = REPO_ROOT
    assert root is not None
    skills_dir = root / "skills"
    if not skills_dir.is_dir():
        problems.append("skills/ is missing")
        return

    readme = skills_dir / "README.md"
    readme_text = readme.read_text(encoding="utf-8") if readme.exists() else ""
    if not readme.exists():
        problems.append("skills/README.md is missing")

    skill_dirs = sorted(p.parent for p in skills_dir.rglob("SKILL.md"))
    for path in markdown_files():
        text = path.read_text(encoding="utf-8")
        rel = path.relative_to(root)
        if OLD_PACKAGE in text:
            problems.append(f"{rel}: contains removed package ID `{OLD_PACKAGE}`")
        if LINE_CITATION.search(text):
            problems.append(f"{rel}: contains a .cs:<line> citation")
        for match in OLD_PACKAGE_VERSION.finditer(text):
            problems.append(f"{rel}: contains stale package version `{match.group(0)}`")
        check_links(path, problems)

    for directory in skill_dirs:
        rel = directory.relative_to(root)
        if directory.name not in readme_text:
            problems.append(f"{rel}: not listed in skills/README.md")
        check_frontmatter(directory / "SKILL.md", problems)
        references = directory / "references"
        if references.is_dir():
            allowed = {"practices", "pitfalls"}
            unexpected = [
                entry.name
                for entry in references.iterdir()
                if entry.name not in allowed
            ]
            if unexpected:
                problems.append(
                    f"{rel}/references: unexpected entries "
                    + ", ".join(sorted(unexpected))
                )


def analyze(branch: str, base: str | None) -> tuple[list[Commit], list[str]]:
    _, base_sha = resolve_base(branch, base)
    commits = commit_range(branch, base_sha)
    problems = check_commits(commits)
    check_tree(problems)
    return commits, problems


def main() -> int:
    global REPO_ROOT
    parser = argparse.ArgumentParser(description="Gate skill commits and the skills tree before a push.")
    parser.add_argument("--repo", help="repository worktree (default: current)")
    parser.add_argument("--branch", help="branch to check (default: current)")
    parser.add_argument("--base", help="explicit unpushed baseline")
    args = parser.parse_args()

    REPO_ROOT = Path(args.repo).resolve() if args.repo else discover_root()
    branch = args.branch or run_git(
        "symbolic-ref", "--short", "HEAD", check=False
    ).stdout.strip()
    if not branch:
        print("verdict: FAIL (detached HEAD)")
        return 2

    commits, problems = analyze(branch, args.base)
    skill_commits = [c for c in commits if any(is_skill_path(f) for f in c.files)]
    print(f"repo   {REPO_ROOT}")
    print(f"branch {branch}")
    print(f"range  {len(commits)} unpushed commit(s), {len(skill_commits)} touching skills/**")
    for commit in skill_commits:
        print(f"  {commit.sha[:8]}  {commit.subject}")

    if problems:
        for problem in problems:
            print(f"  [ERROR] {problem}")
        print(f"verdict: FAIL ({len(problems)} problem(s))")
        return 1

    print("verdict: OK")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except GitError as exc:
        print(f"error: {exc}", file=sys.stderr)
        raise SystemExit(2)

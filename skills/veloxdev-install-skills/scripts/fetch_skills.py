#!/usr/bin/env python3
"""Install or update every VeloxDev skill from GitHub without cloning the repository.

The skills tree is discovered dynamically from the GitHub tree API, so a skill
added to or removed from the repository later needs no change here. If the tree
API is unavailable, the repository tarball is downloaded from codeload.github.com
and only the files under the skills subdirectory are read.

Python 3 standard library only; runs on Windows, macOS and Linux.
"""

from __future__ import annotations

import argparse
import http.client
import json
import os
import re
import shutil
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path, PureWindowsPath

DEFAULT_REPO = "Axvser/VeloxDev"
DEFAULT_SUBDIR = "skills"
FALLBACK_REF = "master"
MANIFEST_NAME = ".veloxdev-skills.json"
SCHEMA = 1
USER_AGENT = "veloxdev-skills-fetcher/1"
API = "https://api.github.com"
RAW = "https://raw.githubusercontent.com"
CODELOAD = "https://codeload.github.com"
TRANSIENT_STATUS = {408, 425, 429, 500, 502, 503, 504}
MAX_ATTEMPTS = 4


class FetchError(RuntimeError):
    """A failure the command reports and exits non-zero for."""

    def __init__(self, kind: str, message: str, status: int | None = None) -> None:
        super().__init__(message)
        self.kind = kind
        self.status = status


def _retry_after(exc: urllib.error.HTTPError) -> float | None:
    value = exc.headers.get("Retry-After") if exc.headers else None
    try:
        return min(float(value), 10.0) if value is not None else None
    except (TypeError, ValueError):
        return None


def _backoff(attempt: int, retry_after: float | None) -> None:
    delay = retry_after if retry_after is not None else min(0.5 * (2 ** attempt), 4.0)
    time.sleep(delay)


def _http_error(url: str, exc: urllib.error.HTTPError) -> FetchError:
    detail = ""
    try:
        body = exc.read(8192).decode("utf-8", "replace").strip()
    except Exception:
        body = ""
    if body:
        try:
            parsed = json.loads(body)
            detail = parsed.get("message") if isinstance(parsed, dict) else None
        except ValueError:
            detail = body[:300]
    message = f"HTTP {exc.code} for {url}"
    if detail:
        message += f": {detail}"
    remaining = exc.headers.get("X-RateLimit-Remaining") if exc.headers else None
    if exc.code == 403 and remaining == "0":
        message += " (GitHub API rate limit exceeded; set GITHUB_TOKEN to raise it)"
    return FetchError("http", message, exc.code)


class HttpClient:
    def __init__(self, timeout: float, token: str | None) -> None:
        self.timeout = timeout
        self.token = token

    def headers(self, accept: str, auth: bool) -> dict[str, str]:
        headers = {
            "User-Agent": USER_AGENT,
            "Accept": accept,
            "X-GitHub-Api-Version": "2022-11-28",
        }
        if auth and self.token:
            headers["Authorization"] = f"Bearer {self.token}"
        return headers

    def get(
        self,
        url: str,
        *,
        accept: str = "application/vnd.github+json",
        auth: bool = True,
    ) -> bytes:
        headers = self.headers(accept, auth)
        for attempt in range(MAX_ATTEMPTS):
            request = urllib.request.Request(url, headers=headers)
            try:
                with urllib.request.urlopen(request, timeout=self.timeout) as response:
                    return response.read()
            except urllib.error.HTTPError as exc:
                retry_after = _retry_after(exc)
                transient = exc.code in TRANSIENT_STATUS or (
                    exc.code == 403 and retry_after is not None
                )
                if transient and attempt + 1 < MAX_ATTEMPTS:
                    _backoff(attempt, retry_after)
                    continue
                raise _http_error(url, exc) from exc
            except (OSError, http.client.HTTPException) as exc:
                if attempt + 1 < MAX_ATTEMPTS:
                    _backoff(attempt, None)
                    continue
                raise FetchError("network", f"cannot reach {url}: {exc}") from exc
        raise FetchError("network", f"cannot reach {url}")


def _as_json(data: bytes, what: str):
    try:
        return json.loads(data.decode("utf-8"))
    except (UnicodeDecodeError, ValueError) as exc:
        raise FetchError("parse", f"cannot parse {what}: {exc}") from exc


def validate_repo(value: str) -> str:
    text = value.strip()
    if not re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", text):
        raise FetchError("usage", "--repo must be owner/name")
    return text


def normalize_subdir(value: str) -> str:
    text = value.replace("\\", "/").strip().strip("/")
    parts = [part for part in text.split("/") if part not in ("", ".")]
    if not parts or any(part == ".." for part in parts):
        raise FetchError("usage", "--subdir must name a directory inside the repository")
    if PureWindowsPath(text).drive or PureWindowsPath(text).is_absolute():
        raise FetchError("usage", "--subdir must be a relative path")
    return "/".join(parts)


def validate_rel(rel: str) -> str:
    if not rel or "\x00" in rel:
        raise FetchError("validation", f"invalid remote path: {rel!r}")
    if rel.startswith(("/", "\\")):
        raise FetchError("validation", f"absolute remote path: {rel!r}")
    if PureWindowsPath(rel).drive:
        raise FetchError("validation", f"drive-qualified remote path: {rel!r}")
    parts = [part for part in rel.replace("\\", "/").split("/") if part not in ("", ".")]
    if not parts or any(part == ".." for part in parts):
        raise FetchError("validation", f"unsafe remote path: {rel!r}")
    return "/".join(parts)


def is_within(base: Path, target: Path) -> bool:
    try:
        base_real = base.resolve()
        target_real = target.resolve(strict=False)
    except OSError:
        base_real = Path(os.path.abspath(base))
        target_real = Path(os.path.abspath(target))
    try:
        return os.path.commonpath([str(base_real), str(target_real)]) == str(base_real)
    except ValueError:
        return False


def target_for(dest: Path, rel: str) -> Path:
    normalized = validate_rel(rel)
    target = dest.joinpath(*normalized.split("/"))
    if not is_within(dest, target):
        raise FetchError("validation", f"remote path escapes destination: {rel!r}")
    return target


def fetch_repo_metadata(client: HttpClient, repo: str):
    try:
        data = _as_json(client.get(f"{API}/repos/{repo}"), "repository metadata")
    except FetchError as exc:
        return None, f"repository metadata unavailable ({exc})"
    if not isinstance(data, dict):
        return None, "repository metadata is not a JSON object"
    return data, None


def resolve_ref(client: HttpClient, repo: str, requested: str | None):
    metadata, warning = fetch_repo_metadata(client, repo)
    default = (metadata or {}).get("default_branch")
    ref = requested or (default if isinstance(default, str) and default else FALLBACK_REF)
    private = bool((metadata or {}).get("private"))
    return ref, private, warning


def resolve_commit(client: HttpClient, repo: str, ref: str) -> str | None:
    # The tarball root usually names the commit; this covers branch refs.
    try:
        data = _as_json(
            client.get(f"{API}/repos/{repo}/commits/{urllib.parse.quote(ref, safe='')}"),
            "commit",
        )
    except FetchError:
        return None
    sha = data.get("sha") if isinstance(data, dict) else None
    return sha if isinstance(sha, str) else None


def list_tree(client: HttpClient, repo: str, ref: str, subdir: str) -> tuple[list[str], str | None]:
    url = f"{API}/repos/{repo}/git/trees/{urllib.parse.quote(ref, safe='')}?recursive=1"
    data = _as_json(client.get(url), "tree listing")
    if not isinstance(data, dict) or not isinstance(data.get("tree"), list):
        raise FetchError("parse", "tree listing has no tree array")
    if data.get("truncated"):
        raise FetchError("tree", "GitHub returned a truncated tree listing")

    prefix = subdir + "/"
    paths: list[str] = []
    seen: set[str] = set()
    for entry in data["tree"]:
        if not isinstance(entry, dict):
            continue
        if entry.get("type") != "blob" or entry.get("mode") == "120000":
            continue
        remote_path = entry.get("path")
        if not isinstance(remote_path, str) or not remote_path.startswith(prefix):
            continue
        rel = validate_rel(remote_path[len(prefix):])
        if rel not in seen:
            seen.add(rel)
            paths.append(rel)
    if not paths:
        raise FetchError("validation", f"no files found under {subdir!r} in {repo}@{ref}")
    return paths, data.get("sha")


def select_skill_files(paths: list[str]) -> tuple[list[str], list[str]]:
    """Keep only files inside directories that contain a top-level SKILL.md."""
    skills = {
        path.split("/", 1)[0]
        for path in paths
        if path.count("/") == 1 and path.endswith("/SKILL.md")
    }
    if not skills:
        raise FetchError("validation", "no <skill>/SKILL.md found in the downloaded tree")
    if MANIFEST_NAME in skills:
        raise FetchError(
            "validation", f"skill directory {MANIFEST_NAME!r} conflicts with the manifest"
        )
    selected = sorted(path for path in paths if path.split("/", 1)[0] in skills)
    return selected, sorted(skills)


def download_contents(client: HttpClient, repo: str, ref: str, remote_path: str) -> bytes:
    if not client.token:
        raise FetchError(
            "auth",
            f"{repo} is private or not readable; set GITHUB_TOKEN",
            404,
        )
    url = (
        f"{API}/repos/{repo}/contents/{urllib.parse.quote(remote_path, safe='/')}"
        f"?ref={urllib.parse.quote(ref, safe='')}"
    )
    return client.get(url, accept="application/vnd.github.raw")


def download_files(
    client: HttpClient,
    repo: str,
    ref: str,
    subdir: str,
    paths: list[str],
    private: bool,
) -> dict[str, bytes]:
    raw_prefix = f"{RAW}/{repo}/{urllib.parse.quote(ref, safe='/')}/"

    def fetch_one(rel: str) -> tuple[str, bytes]:
        remote_path = f"{subdir}/{rel}"
        try:
            if private:
                data = download_contents(client, repo, ref, remote_path)
            else:
                raw_url = raw_prefix + urllib.parse.quote(remote_path, safe="/")
                try:
                    data = client.get(raw_url, accept="*/*", auth=False)
                except FetchError as exc:
                    # A private repo is not readable through raw.githubusercontent.com.
                    if exc.status == 404 and client.token:
                        data = download_contents(client, repo, ref, remote_path)
                    else:
                        raise
        except FetchError as exc:
            hint = ""
            if exc.status == 404 and not client.token:
                hint = " (private repositories need GITHUB_TOKEN)"
            raise FetchError(
                exc.kind,
                f"cannot download {remote_path!r}: {exc}{hint}",
                exc.status,
            ) from exc
        return rel, data

    # Each request opens its own connection, so a handful of workers keeps a
    # full install short without approaching GitHub's raw/API limits.
    files: dict[str, bytes] = {}
    workers = min(8, max(1, len(paths)))
    with ThreadPoolExecutor(max_workers=workers) as pool:
        futures = {pool.submit(fetch_one, rel): rel for rel in paths}
        try:
            for future in as_completed(futures):
                rel, data = future.result()
                files[rel] = data
        except BaseException:
            for future in futures:
                future.cancel()
            raise
    return {rel: files[rel] for rel in paths}


def download_to_temp(client: HttpClient, url: str) -> Path:
    fd, name = tempfile.mkstemp(prefix="veloxdev-skills-", suffix=".tar.gz")
    os.close(fd)
    target = Path(name)
    try:
        for attempt in range(MAX_ATTEMPTS):
            request = urllib.request.Request(url, headers=client.headers("application/x-gzip", True))
            try:
                with urllib.request.urlopen(request, timeout=client.timeout) as response:
                    with open(target, "wb") as out:
                        shutil.copyfileobj(response, out, length=256 * 1024)
                return target
            except urllib.error.HTTPError as exc:
                retry_after = _retry_after(exc)
                transient = exc.code in TRANSIENT_STATUS or (
                    exc.code == 403 and retry_after is not None
                )
                if transient and attempt + 1 < MAX_ATTEMPTS:
                    _backoff(attempt, retry_after)
                    continue
                raise _http_error(url, exc) from exc
            except (OSError, http.client.HTTPException) as exc:
                if attempt + 1 < MAX_ATTEMPTS:
                    _backoff(attempt, None)
                    continue
                raise FetchError("network", f"cannot download {url}: {exc}") from exc
        raise FetchError("network", f"cannot download {url}")
    except BaseException:
        try:
            target.unlink()
        except OSError:
            pass
        raise


def extract_skills(archive: Path, subdir: str) -> tuple[dict[str, bytes], str | None]:
    """Read only the skills subdirectory out of a GitHub tarball."""
    wanted = subdir.split("/")
    files: dict[str, bytes] = {}
    commit: str | None = None
    try:
        with tarfile.open(archive, "r:gz") as tar:
            for member in tar:
                if not member.isreg():
                    continue
                name = member.name.replace("\\", "/")
                if name.startswith("/") or PureWindowsPath(member.name).drive:
                    raise FetchError("parse", f"archive contains an absolute path: {member.name!r}")
                parts = [part for part in name.split("/") if part not in ("", ".")]
                if ".." in parts:
                    raise FetchError("parse", f"archive contains a parent path: {member.name!r}")
                if len(parts) < 2:
                    continue
                # GitHub archives wrap everything in one root directory; drop it.
                rest = parts[1:]
                if rest[: len(wanted)] != wanted:
                    continue
                rel_parts = rest[len(wanted):]
                if not rel_parts:
                    continue
                rel = validate_rel("/".join(rel_parts))
                stream = tar.extractfile(member)
                if stream is None:
                    continue
                data = stream.read()
                if rel in files and files[rel] != data:
                    raise FetchError("parse", f"archive has conflicting copies of {rel!r}")
                files[rel] = data
                if commit is None:
                    suffix = parts[0].rsplit("-", 1)[-1]
                    if re.fullmatch(r"[0-9a-f]{7,40}", suffix):
                        commit = suffix
    except (tarfile.TarError, OSError, EOFError) as exc:
        raise FetchError("parse", f"cannot read repository tarball: {exc}") from exc
    if not files:
        raise FetchError("validation", f"tarball contains no files under {subdir!r}")
    return files, commit


def fetch_via_tarball(
    client: HttpClient, repo: str, ref: str, subdir: str
) -> tuple[dict[str, bytes], str | None]:
    urls = [f"{CODELOAD}/{repo}/tar.gz/{urllib.parse.quote(ref, safe='/')}"]
    if client.token:
        urls.append(f"{API}/repos/{repo}/tarball/{urllib.parse.quote(ref, safe='/')}")
    errors: list[str] = []
    for url in urls:
        temp_path: Path | None = None
        try:
            temp_path = download_to_temp(client, url)
            files, commit = extract_skills(temp_path, subdir)
            return files, commit
        except FetchError as exc:
            errors.append(str(exc))
            if exc.kind == "validation":
                raise
        finally:
            if temp_path is not None:
                try:
                    temp_path.unlink()
                except OSError:
                    pass
    raise FetchError("network", "tarball fallback failed: " + " | ".join(errors))


def load_manifest(dest: Path) -> dict | None:
    path = dest / MANIFEST_NAME
    if not path.exists():
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, ValueError) as exc:
        raise FetchError("parse", f"cannot read {path}: {exc}; delete it to proceed") from exc
    if not isinstance(data, dict):
        raise FetchError("parse", f"{path} is not a JSON object; delete it to proceed")
    managed = data.get("files")
    if not isinstance(managed, list) or not all(isinstance(item, str) for item in managed):
        raise FetchError("parse", f"{path} has no valid 'files' list; delete it to proceed")
    return data


def build_manifest(
    repo: str,
    ref: str,
    tree: str | None,
    commit: str | None,
    subdir: str,
    managed: set[str],
) -> dict:
    return {
        "schema": SCHEMA,
        "repo": repo,
        "ref": ref,
        "tree": tree,
        "commit": commit,
        "subdir": subdir,
        "files": sorted(managed),
    }


def manifest_is_current(old: dict | None, new: dict) -> bool:
    if not isinstance(old, dict):
        return False
    for key, value in new.items():
        if key == "files":
            if not isinstance(old.get(key), list) or set(old[key]) != set(value):
                return False
        elif old.get(key) != value:
            return False
    return True


def manifest_bytes(manifest: dict) -> bytes:
    return (json.dumps(manifest, indent=2, sort_keys=True) + "\n").encode("utf-8")


def build_plan(
    dest: Path,
    files: dict[str, bytes],
    old: dict | None,
    repo: str,
    ref: str,
    tree: str | None,
    commit: str | None,
    subdir: str,
    clean: bool,
    warnings: list[str],
) -> dict:
    written: list[str] = []
    unchanged: list[str] = []
    for rel in sorted(files):
        target = target_for(dest, rel)
        if target.exists() and not target.is_file():
            raise FetchError("io", f"destination path is not a regular file: {target}")
        if target.is_file():
            try:
                if target.read_bytes() == files[rel]:
                    unchanged.append(rel)
                    continue
            except OSError as exc:
                raise FetchError("io", f"cannot read {target}: {exc}") from exc
        written.append(rel)

    compatible = (
        isinstance(old, dict)
        and old.get("repo") == repo
        and old.get("subdir") == subdir
    )
    if old is not None and not compatible:
        warnings.append(
            f"existing manifest belongs to {old.get('repo')!r}/{old.get('subdir')!r}; "
            "its files are left untouched"
        )

    removed: list[str] = []
    stale: list[str] = []
    if compatible:
        for rel in old.get("files", []):
            if rel in files or rel == MANIFEST_NAME:
                continue
            try:
                target = target_for(dest, rel)
            except FetchError:
                warnings.append(f"manifest entry is unsafe and was ignored: {rel!r}")
                continue
            if target.is_file():
                (removed if clean else stale).append(rel)

    managed = set(files) | set(stale)
    manifest = build_manifest(repo, ref, tree, commit, subdir, managed)
    return {
        "written": written,
        "unchanged": unchanged,
        "removed": removed,
        "stale": stale,
        "manifest": manifest,
        "manifest_changed": not manifest_is_current(old, manifest),
    }


def atomic_write(target: Path, data: bytes) -> None:
    try:
        target.parent.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        raise FetchError("io", f"cannot create {target.parent}: {exc}") from exc
    fd, name = tempfile.mkstemp(prefix=".veloxdev-", dir=str(target.parent))
    temp_path = Path(name)
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temp_path, target)
    except OSError as exc:
        try:
            temp_path.unlink()
        except OSError:
            pass
        raise FetchError("io", f"cannot write {target}: {exc}") from exc
    except BaseException:
        try:
            temp_path.unlink()
        except OSError:
            pass
        raise


def apply_plan(dest: Path, files: dict[str, bytes], plan: dict) -> None:
    if dest.exists() and not dest.is_dir():
        raise FetchError("io", f"destination is not a directory: {dest}")
    try:
        dest.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        raise FetchError("io", f"cannot create {dest}: {exc}") from exc
    for rel in plan["written"]:
        atomic_write(target_for(dest, rel), files[rel])
    for rel in plan["removed"]:
        target = target_for(dest, rel)
        try:
            target.unlink()
        except FileNotFoundError:
            pass
        except OSError as exc:
            raise FetchError("io", f"cannot remove {target}: {exc}") from exc
    if plan["manifest_changed"]:
        atomic_write(dest / MANIFEST_NAME, manifest_bytes(plan["manifest"]))


def run(args: argparse.Namespace) -> dict:
    if args.timeout <= 0:
        raise FetchError("usage", "--timeout must be positive")
    if not args.dest.strip():
        raise FetchError("usage", "--dest cannot be empty")
    requested_ref = args.ref.strip() if isinstance(args.ref, str) else None
    if requested_ref == "":
        raise FetchError("usage", "--ref cannot be empty")

    repo = validate_repo(args.repo)
    subdir = normalize_subdir(args.subdir)
    dest = Path(os.path.abspath(str(Path(args.dest).expanduser())))
    token = os.environ.get("GITHUB_TOKEN") or None
    client = HttpClient(args.timeout, token)
    warnings: list[str] = []
    old = load_manifest(dest)

    ref, private, warning = resolve_ref(client, repo, requested_ref)
    if warning:
        warnings.append(warning)

    tree: str | None = None
    commit: str | None = None
    source = "tree"
    try:
        paths, tree = list_tree(client, repo, ref, subdir)
        selected, skills = select_skill_files(paths)
        files = download_files(client, repo, ref, subdir, selected, private)
    except FetchError as exc:
        if exc.kind == "validation":
            raise
        warnings.append(f"github tree unavailable ({exc}); using the repository tarball")
        source = "tarball"
        try:
            files, commit = fetch_via_tarball(client, repo, ref, subdir)
        except FetchError as fallback_exc:
            hint = "" if token else " (private repositories need GITHUB_TOKEN)"
            raise FetchError(fallback_exc.kind, f"{fallback_exc}{hint}") from fallback_exc
        if commit is None:
            commit = resolve_commit(client, repo, ref)
        selected, skills = select_skill_files(sorted(files))
        files = {rel: files[rel] for rel in selected}

    plan = build_plan(
        dest, files, old, repo, ref, tree, commit, subdir, args.clean, warnings
    )
    pending = bool(
        plan["written"] or plan["removed"] or plan["stale"] or plan["manifest_changed"]
    )
    if not (args.dry_run or args.check):
        apply_plan(dest, files, plan)

    return {
        "ok": True,
        "repo": repo,
        "ref": ref,
        "subdir": subdir,
        "source": source,
        "tree": tree,
        "commit": commit,
        "destination": str(dest),
        "dry_run": args.dry_run,
        "check": args.check,
        "clean": args.clean,
        "skills": skills,
        "files": {
            "written": plan["written"],
            "unchanged": plan["unchanged"],
            "removed": plan["removed"],
            "stale": plan["stale"],
        },
        "counts": {
            "skills": len(skills),
            "files": len(files),
            "written": len(plan["written"]),
            "unchanged": len(plan["unchanged"]),
            "removed": len(plan["removed"]),
            "stale": len(plan["stale"]),
        },
        "manifest": {
            "path": str(dest / MANIFEST_NAME),
            "changed": plan["manifest_changed"],
        },
        "up_to_date": not pending,
        "warnings": warnings,
    }


def print_summary(result: dict) -> None:
    files = result["files"]
    mode = "check" if result["check"] else "dry run" if result["dry_run"] else "apply"
    source = result["source"]
    if result.get("tree"):
        source += f", sha {result['tree'][:12]}"
    if result.get("commit"):
        source += f", commit {result['commit'][:12]}"
    print(
        f"VeloxDev skills: {result['counts']['skills']} skill(s), "
        f"{result['counts']['files']} file(s)"
    )
    print(f"  repo       {result['repo']}@{result['ref']}")
    print(f"  source     {source}")
    print(f"  dest       {result['destination']}")
    print(f"  mode       {mode}")
    print(f"  written    {len(files['written'])}")
    print(f"  unchanged  {len(files['unchanged'])}")
    print(f"  removed    {len(files['removed'])}")
    if files["stale"]:
        print(f"  stale kept {len(files['stale'])} (--no-clean)")
    print(f"  manifest   {'changed' if result['manifest']['changed'] else 'unchanged'}")
    print("  skills     " + ", ".join(result["skills"]))
    if result["check"] or result["dry_run"]:
        status = "up to date" if result["up_to_date"] else "changes pending"
        print(f"  status     {status}")
    for warning in result["warnings"]:
        print(f"  warning    {warning}", file=sys.stderr)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description=(
            "Install or update every VeloxDev skill from GitHub without cloning. "
            "Skills are discovered dynamically, and only files inside skill "
            "directories (those with SKILL.md) are managed."
        )
    )
    parser.add_argument("--repo", default=DEFAULT_REPO, metavar="OWNER/NAME")
    parser.add_argument(
        "--ref",
        default=None,
        help="branch, tag or commit (default: the repository's default branch)",
    )
    parser.add_argument(
        "--dest",
        default=str(Path.home() / ".veloxdev" / "skills"),
        help="destination skills root (default: ~/.veloxdev/skills)",
    )
    parser.add_argument("--subdir", default=DEFAULT_SUBDIR, help="repository subdirectory (default: skills)")
    parser.add_argument("--dry-run", action="store_true", help="fetch and compare without writing")
    parser.add_argument(
        "--check",
        action="store_true",
        help="fetch and compare without writing; exit 1 when changes are pending",
    )
    parser.add_argument("--json", action="store_true", help="print one JSON object")
    parser.add_argument(
        "--clean",
        dest="clean",
        action="store_true",
        default=True,
        help="remove stale files listed in the manifest (default)",
    )
    parser.add_argument(
        "--no-clean",
        dest="clean",
        action="store_false",
        help="keep stale files and leave them in the manifest",
    )
    parser.add_argument(
        "--timeout",
        type=float,
        default=30.0,
        metavar="SECONDS",
        help="per-request timeout (default: 30)",
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        result = run(args)
    except FetchError as exc:
        if args.json:
            print(json.dumps({"ok": False, "kind": exc.kind, "error": str(exc)}))
        else:
            print(f"error: {exc}", file=sys.stderr)
        return 2

    if args.json:
        print(json.dumps(result, indent=2))
    else:
        print_summary(result)
    if args.check and not result["up_to_date"]:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

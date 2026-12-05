#!/usr/bin/env python3
"""Cross-session coordination for VeloxDev worktrees, diff copies and leases.

State lives in ``<main worktree>/.veloxdev/coord.db`` (SQLite, WAL).  The
directory is ignored by git: it is local runtime state, never part of the
repository.  Diff copies resolve the same database through the
``.git/veloxdev-base.json`` marker written when the copy is created, so every
session on this machine reads one set of lease and copy rows.

Commands:
    acquire / renew / release / status   lease locks
    prune                               drop expired locks and old history
    migrate                             import legacy directory leases
    doctor                              reconcile the database with the disk
    copy add/list/show/set-state/scan/adopt/gc
    temp add/list/check/clean/remove
                                        differential-copy registry
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import socket
import sqlite3
import stat
import subprocess
import sys
import time
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
from pathlib import Path

OWNER_ENV = "VELOXDEV_SESSION_ID"
DB_ENV = "VELOXDEV_COORD_DB"
STATE_DIR = ".veloxdev"
DB_NAME = "coord.db"
BASE_MARKER = Path(".git") / "veloxdev-base.json"
COPY_PREFIX = "VeloxDev-"
DEFAULT_TTL_MINUTES = 20.0
DEFAULT_WAIT_SECONDS = 0.0
SCOPE_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9:._-]{0,63}$")
SLUG_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")
COPY_STATES = ("active", "merged", "abandoned", "deleting", "deleted")
MOVES = {
    "active": {"merged", "abandoned"},
    "merged": set(),
    "abandoned": set(),
    "deleting": {"abandoned", "deleted"},
    "deleted": set(),
}

SCHEMA = """
CREATE TABLE IF NOT EXISTS locks (
    scope        TEXT PRIMARY KEY,
    owner        TEXT NOT NULL,
    host         TEXT NOT NULL,
    pid          INTEGER,
    note         TEXT NOT NULL DEFAULT '',
    acquired_at  TEXT NOT NULL,
    heartbeat_at TEXT NOT NULL,
    expires_at   TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS locks_expires ON locks(expires_at);

CREATE TABLE IF NOT EXISTS copies (
    slug        TEXT PRIMARY KEY,
    path        TEXT NOT NULL UNIQUE,
    session     TEXT NOT NULL,
    base_json   TEXT NOT NULL DEFAULT '{}',
    state       TEXT NOT NULL CHECK (state IN
                ('active','merged','abandoned','deleting','deleted')),
    note        TEXT NOT NULL DEFAULT '',
    created_at  TEXT NOT NULL,
    updated_at  TEXT NOT NULL,
    merged_at   TEXT,
    deleted_at  TEXT
);

CREATE TABLE IF NOT EXISTS copy_events (
    id     INTEGER PRIMARY KEY AUTOINCREMENT,
    at     TEXT NOT NULL,
    slug   TEXT NOT NULL,
    kind   TEXT NOT NULL,
    detail TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS copy_events_slug ON copy_events(slug, id);

CREATE TABLE IF NOT EXISTS temp_dirs (
    path       TEXT PRIMARY KEY,
    note       TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);
"""


class CoordError(RuntimeError):
    pass


class Held(CoordError):
    def __init__(self, scope: str, detail: str) -> None:
        super().__init__(f"{scope}: {detail}")
        self.scope = scope
        self.detail = detail


def utcnow() -> datetime:
    return datetime.now(timezone.utc)


def iso(value: datetime) -> str:
    return value.replace(microsecond=0).isoformat()


def parse_iso(value: str) -> datetime:
    parsed = datetime.fromisoformat(value)
    return parsed if parsed.tzinfo is not None else parsed.replace(tzinfo=timezone.utc)


def describe_holder(row: sqlite3.Row | None) -> str:
    if row is None:
        return "held by another session"
    note = row["note"]
    suffix = f" ({note})" if note else ""
    return f"held by {row['owner']}, expires {row['expires_at']}{suffix}"


def connect(db_path: Path) -> sqlite3.Connection:
    db_path.parent.mkdir(parents=True, exist_ok=True)
    connection = sqlite3.connect(str(db_path), timeout=5.0, isolation_level=None)
    connection.row_factory = sqlite3.Row
    connection.execute("PRAGMA journal_mode=WAL")
    connection.execute("PRAGMA synchronous=FULL")
    connection.execute("PRAGMA busy_timeout=5000")
    connection.executescript(SCHEMA)
    connection.execute("PRAGMA user_version=1")
    return connection


@contextmanager
def immediate(connection: sqlite3.Connection):
    connection.execute("BEGIN IMMEDIATE")
    try:
        yield
    except BaseException:
        connection.execute("ROLLBACK")
        raise
    else:
        connection.execute("COMMIT")


def remove_tree(path: Path) -> None:
    def clear_read_only(function, target, _error):
        os.chmod(target, stat.S_IWRITE)
        function(target)

    shutil.rmtree(path, onerror=clear_read_only)


def run_git(path: Path, *args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        ["git", "-C", str(path), *args],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )


def git_toplevel(start: Path) -> Path:
    result = run_git(start, "rev-parse", "--show-toplevel")
    if result.returncode != 0:
        raise CoordError(f"not inside a git worktree: {start}")
    return Path(result.stdout.strip()).resolve()


def superproject(start: Path) -> Path | None:
    result = run_git(start, "rev-parse", "--show-superproject-working-tree")
    if result.returncode == 0 and result.stdout.strip():
        return Path(result.stdout.strip()).resolve()
    return None


def resolve_repo_root(start: Path) -> Path:
    parent = superproject(start)
    return parent if parent is not None else git_toplevel(start)


def resolve_db_path(explicit: str | None, start: Path | None = None) -> Path:
    if explicit:
        return Path(explicit).expanduser().resolve()
    configured = os.environ.get(DB_ENV)
    if configured:
        return Path(configured).expanduser().resolve()
    start = Path.cwd() if start is None else start
    root = resolve_repo_root(start)
    marker = root / BASE_MARKER
    if marker.is_file():
        try:
            data = json.loads(marker.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            raise CoordError(f"cannot read {marker}: {error}") from error
        recorded = data.get("coord_db")
        if isinstance(recorded, str) and recorded.strip():
            return Path(recorded).expanduser().resolve()
        parent_root = data.get("parent_root")
        if isinstance(parent_root, str) and parent_root.strip():
            return (Path(parent_root).expanduser() / STATE_DIR / DB_NAME).resolve()
        raise CoordError(
            f"{marker} records neither coord_db nor parent_root; "
            f"run from the main worktree or set {DB_ENV}"
        )
    if root.name.startswith(COPY_PREFIX):
        raise CoordError(
            f"{root} looks like a diff copy without {BASE_MARKER}; "
            f"run from the main worktree or set {DB_ENV}"
        )
    return (root / STATE_DIR / DB_NAME).resolve()


def repo_root_for_copies(start: Path) -> Path:
    root = resolve_repo_root(start)
    if (root / BASE_MARKER).is_file():
        raise CoordError(
            "copy commands must run from the main worktree, not from a diff copy"
        )
    return root


def normalize_scope(scope: str) -> str:
    scope = scope.strip()
    if not SCOPE_RE.fullmatch(scope):
        raise CoordError(
            f"invalid scope {scope!r}: use 1-64 characters from [A-Za-z0-9:._-], "
            "starting with a letter or digit"
        )
    return scope


def require_owner(value: str | None) -> str:
    owner = value or os.environ.get(OWNER_ENV)
    if not owner:
        raise CoordError(
            f"missing owner: export {OWNER_ENV} or pass --owner; "
            "parent sessions set it once and subagents reuse the same value"
        )
    return owner.strip()


def placeholders(items: list[str]) -> str:
    return ",".join("?" for _ in items)


def acquire(
    connection: sqlite3.Connection,
    scopes: list[str],
    owner: str,
    ttl_minutes: float,
    note: str | None,
    wait_seconds: float,
) -> datetime:
    if ttl_minutes <= 0:
        raise CoordError("--ttl must be greater than zero")
    if wait_seconds < 0:
        raise CoordError("--wait cannot be negative")
    ordered = sorted({normalize_scope(scope) for scope in scopes})
    deadline = time.monotonic() + wait_seconds
    delay = 0.25
    while True:
        try:
            with immediate(connection):
                rows = {
                    row["scope"]: row
                    for row in connection.execute(
                        f"SELECT * FROM locks WHERE scope IN ({placeholders(ordered)})",
                        ordered,
                    )
                }
                now = utcnow()
                expiry = (now + timedelta(minutes=ttl_minutes)).replace(microsecond=0)
                result = expiry
                for scope in ordered:
                    row = rows.get(scope)
                    if row is not None and row["owner"] != owner and parse_iso(row["expires_at"]) > now:
                        raise Held(scope, describe_holder(row))
                    if row is None:
                        connection.execute(
                            "INSERT INTO locks(scope, owner, host, pid, note, acquired_at, heartbeat_at, expires_at) "
                            "VALUES(?,?,?,?,?,?,?,?)",
                            (
                                scope,
                                owner,
                                socket.gethostname(),
                                os.getpid(),
                                note or "",
                                iso(now),
                                iso(now),
                                iso(expiry),
                            ),
                        )
                    elif row["owner"] == owner:
                        refreshed = max(parse_iso(row["expires_at"]), expiry)
                        result = max(result, refreshed)
                        connection.execute(
                            "UPDATE locks SET host=?, pid=?, heartbeat_at=?, expires_at=?, "
                            "note=COALESCE(?, note) WHERE scope=?",
                            (
                                socket.gethostname(),
                                os.getpid(),
                                iso(now),
                                iso(refreshed),
                                note,
                                scope,
                            ),
                        )
                    else:
                        connection.execute(
                            "UPDATE locks SET owner=?, host=?, pid=?, note=COALESCE(?, ''), "
                            "acquired_at=?, heartbeat_at=?, expires_at=? WHERE scope=?",
                            (
                                owner,
                                socket.gethostname(),
                                os.getpid(),
                                note,
                                iso(now),
                                iso(now),
                                iso(expiry),
                                scope,
                            ),
                        )
            return result
        except Held:
            if time.monotonic() >= deadline:
                raise
            time.sleep(delay)
            delay = min(2.0, delay * 1.5)
        except sqlite3.OperationalError as error:
            if "locked" not in str(error).lower() and "busy" not in str(error).lower():
                raise
            if time.monotonic() >= deadline:
                raise CoordError(f"database is locked: {error}") from error
            time.sleep(delay)
            delay = min(2.0, delay * 1.5)


def renew(
    connection: sqlite3.Connection,
    scopes: list[str],
    owner: str,
    ttl_minutes: float,
) -> datetime:
    if ttl_minutes <= 0:
        raise CoordError("--ttl must be greater than zero")
    ordered = sorted({normalize_scope(scope) for scope in scopes})
    now = utcnow()
    expiry = (now + timedelta(minutes=ttl_minutes)).replace(microsecond=0)
    with immediate(connection):
        for scope in ordered:
            row = connection.execute("SELECT * FROM locks WHERE scope=?", (scope,)).fetchone()
            if row is None:
                raise CoordError(f"{scope}: not held")
            if row["owner"] != owner:
                raise CoordError(f"{scope}: held by {row['owner']}")
            connection.execute(
                "UPDATE locks SET heartbeat_at=?, expires_at=? WHERE scope=?",
                (iso(now), iso(max(parse_iso(row["expires_at"]), expiry)), scope),
            )
    return expiry


def release(
    connection: sqlite3.Connection,
    scopes: list[str],
    owner: str,
    force: bool,
) -> None:
    ordered = sorted({normalize_scope(scope) for scope in scopes})
    with immediate(connection):
        rows = {
            row["scope"]: row
            for row in connection.execute(
                f"SELECT * FROM locks WHERE scope IN ({placeholders(ordered)})",
                ordered,
            )
        }
        if not force:
            for scope in ordered:
                row = rows.get(scope)
                if row is not None and row["owner"] != owner:
                    raise CoordError(f"{scope}: held by {row['owner']}")
        connection.execute(
            f"DELETE FROM locks WHERE scope IN ({placeholders(ordered)})",
            ordered,
        )


def expires_remaining(value: str) -> int:
    return max(0, int((parse_iso(value) - utcnow()).total_seconds()))


def row_dict(row: sqlite3.Row) -> dict:
    return {key: row[key] for key in row.keys()}


def record_event(
    connection: sqlite3.Connection,
    slug: str,
    kind: str,
    detail: str = "",
) -> None:
    connection.execute(
        "INSERT INTO copy_events(at, slug, kind, detail) VALUES(?,?,?,?)",
        (iso(utcnow()), slug, kind, detail),
    )


def read_base_marker(path: Path) -> dict | None:
    marker = path / BASE_MARKER
    if not marker.is_file():
        return None
    try:
        data = json.loads(marker.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise CoordError(f"cannot read {marker}: {error}") from error
    if not isinstance(data, dict):
        raise CoordError(f"{marker} is not a JSON object")
    return data


def resolve_base_sha(path: Path, base: dict | None) -> str | None:
    candidates: list[str] = []
    if isinstance(base, dict):
        for key in ("base_commit", "parent"):
            value = base.get(key)
            if isinstance(value, str) and value.strip():
                candidates.append(value.strip())
    for sha in candidates:
        verify = run_git(path, "rev-parse", "--verify", f"{sha}^{{commit}}")
        if verify.returncode == 0 and verify.stdout.strip():
            return sha
    root = run_git(path, "rev-list", "--max-parents=0", "HEAD")
    if root.returncode == 0:
        commits = [line.strip() for line in root.stdout.splitlines() if line.strip()]
        if commits:
            return commits[-1]
    return None


def validate_copy_path(repo_root: Path, slug: str, path: Path) -> Path:
    resolved = path.resolve()
    expected_name = COPY_PREFIX + slug
    if resolved.name != expected_name:
        raise CoordError(f"copy path must be named {expected_name}, got {resolved.name}")
    expected_parent = repo_root.resolve().parent
    if os.path.normcase(str(resolved.parent)) != os.path.normcase(str(expected_parent)):
        raise CoordError(f"copy path must be a sibling of the main worktree: {expected_parent}")
    if not resolved.is_dir():
        raise CoordError(f"copy path does not exist: {resolved}")
    return resolved


def get_copy(connection: sqlite3.Connection, slug: str) -> sqlite3.Row:
    row = connection.execute("SELECT * FROM copies WHERE slug=?", (slug,)).fetchone()
    if row is None:
        raise CoordError(f"no copy registered under {slug!r}")
    return row


def add_copy(
    connection: sqlite3.Connection,
    repo_root: Path,
    slug: str,
    path: str | None,
    session: str,
    state: str,
    note: str,
    require_marker: bool,
) -> sqlite3.Row:
    slug = slug.strip()
    if not SLUG_RE.fullmatch(slug):
        raise CoordError(
            f"invalid slug {slug!r}: use 1-64 characters from [A-Za-z0-9._-], "
            "starting with a letter or digit"
        )
    if state not in ("active", "merged", "abandoned"):
        raise CoordError("copy add/adopt accepts only active, merged or abandoned")
    candidate = Path(path) if path else repo_root.parent / (COPY_PREFIX + slug)
    resolved = validate_copy_path(repo_root, slug, candidate)
    base = read_base_marker(resolved)
    if require_marker and base is None:
        raise CoordError(
            f"{resolved} has no {BASE_MARKER}; use 'copy adopt' for a legacy copy"
        )
    now = iso(utcnow())
    try:
        with immediate(connection):
            connection.execute(
                "INSERT INTO copies(slug, path, session, base_json, state, note, created_at, updated_at) "
                "VALUES(?,?,?,?,?,?,?,?)",
                (
                    slug,
                    str(resolved),
                    session,
                    json.dumps(base or {}, ensure_ascii=False),
                    state,
                    note,
                    now,
                    now,
                ),
            )
            record_event(connection, slug, "created", f"state={state}")
    except sqlite3.IntegrityError as error:
        raise CoordError(f"copy {slug!r} or {resolved} is already registered") from error
    return get_copy(connection, slug)


def set_copy_state(
    connection: sqlite3.Connection,
    slug: str,
    target: str,
    note: str | None,
) -> sqlite3.Row:
    if target not in COPY_STATES:
        raise CoordError(f"unknown state {target!r}")
    now = iso(utcnow())
    with immediate(connection):
        row = connection.execute("SELECT * FROM copies WHERE slug=?", (slug,)).fetchone()
        if row is None:
            raise CoordError(f"no copy registered under {slug!r}")
        current = row["state"]
        if target == current:
            return row
        if target not in MOVES[current]:
            raise CoordError(f"cannot move {slug} from {current} to {target}")
        merged_at = now if target == "merged" else row["merged_at"]
        deleted_at = now if target == "deleted" else row["deleted_at"]
        connection.execute(
            "UPDATE copies SET state=?, note=COALESCE(?, note), updated_at=?, "
            "merged_at=?, deleted_at=? WHERE slug=?",
            (target, note, now, merged_at, deleted_at, slug),
        )
        record_event(connection, slug, "state", f"{current} -> {target}")
    return get_copy(connection, slug)


def copy_lock_row(connection: sqlite3.Connection, slug: str) -> sqlite3.Row | None:
    return connection.execute(
        "SELECT * FROM locks WHERE scope=?", (f"copy:{slug}",)
    ).fetchone()


def copy_rows(connection: sqlite3.Connection, states: list[str] | None) -> list[sqlite3.Row]:
    sql = (
        "SELECT c.*, l.owner AS lock_owner, l.expires_at AS lock_expires_at "
        "FROM copies c LEFT JOIN locks l ON l.scope = 'copy:' || c.slug"
    )
    if states:
        sql += f" WHERE c.state IN ({placeholders(states)})"
    sql += " ORDER BY c.updated_at DESC, c.slug"
    return connection.execute(sql, states or []).fetchall()


def copy_view(connection: sqlite3.Connection, row: sqlite3.Row) -> dict:
    if "lock_owner" in row.keys():
        lock_owner = row["lock_owner"]
        lock_expires = row["lock_expires_at"]
    else:
        lock = copy_lock_row(connection, row["slug"])
        lock_owner = lock["owner"] if lock is not None else None
        lock_expires = lock["expires_at"] if lock is not None else None
    live = bool(lock_expires and parse_iso(lock_expires) > utcnow())
    return {
        **row_dict(row),
        "path_exists": Path(row["path"]).is_dir(),
        "lock_owner": lock_owner,
        "lock_expires_at": lock_expires,
        "lock_live": live,
        "lock_expired": bool(lock_expires and not live),
        "gc_candidate": row["state"] in ("merged", "abandoned") and not live,
    }


def copy_events(connection: sqlite3.Connection, slug: str) -> list[dict]:
    rows = connection.execute(
        "SELECT at, kind, detail FROM copy_events WHERE slug=? ORDER BY id", (slug,)
    ).fetchall()
    return [row_dict(row) for row in rows]


def directory_size(path: Path) -> int:
    total = 0
    for root, _dirs, files in os.walk(path):
        for name in files:
            try:
                total += (Path(root) / name).stat().st_size
            except OSError:
                continue
    return total


def format_size(value: int) -> str:
    size = float(value)
    for unit in ("B", "KiB", "MiB", "GiB", "TiB"):
        if size < 1024 or unit == "TiB":
            return f"{size:.1f} {unit}"
        size /= 1024
    return f"{size:.1f} TiB"


def gc_candidates(connection: sqlite3.Connection, older_than_days: float | None) -> list[sqlite3.Row]:
    cutoff = utcnow() - timedelta(days=older_than_days) if older_than_days is not None else None
    result = []
    for row in connection.execute(
        "SELECT c.*, l.expires_at AS lock_expires_at "
        "FROM copies c LEFT JOIN locks l ON l.scope = 'copy:' || c.slug "
        "WHERE c.state IN ('merged','abandoned')"
    ):
        if row["lock_expires_at"] and parse_iso(row["lock_expires_at"]) > utcnow():
            continue
        if cutoff is not None and parse_iso(row["updated_at"]) > cutoff:
            continue
        result.append(row)
    return result


def verify_deletable(
    repo_root: Path,
    row: sqlite3.Row,
    force: bool,
) -> list[str]:
    reasons: list[str] = []
    path = Path(row["path"])
    try:
        validate_copy_path(repo_root, row["slug"], path)
    except CoordError as error:
        return [str(error)]
    if force:
        return reasons
    try:
        base = json.loads(row["base_json"] or "{}")
    except ValueError:
        base = {}
    sha = resolve_base_sha(path, base)
    if not sha:
        reasons.append("no baseline commit recorded; use --force")
    else:
        log = run_git(path, "log", "--oneline", f"{sha}..HEAD")
        if log.returncode != 0:
            reasons.append("git log failed")
        elif log.stdout.strip():
            reasons.append("has commits after the baseline; use --force")
    status = run_git(path, "status", "--porcelain")
    if status.returncode != 0:
        reasons.append("git status failed")
    elif status.stdout.strip():
        reasons.append("worktree is dirty; use --force")
    return reasons


def delete_copy(
    connection: sqlite3.Connection,
    row: sqlite3.Row,
) -> tuple[bool, str | None]:
    slug = row["slug"]
    now = iso(utcnow())
    with immediate(connection):
        changed = connection.execute(
            "UPDATE copies SET state='deleting', updated_at=? WHERE slug=? AND state=?",
            (now, slug, row["state"]),
        ).rowcount
        if changed != 1:
            return False, "state changed while gc was running"
        record_event(connection, slug, "state", f"{row['state']} -> deleting")
    try:
        remove_tree(Path(row["path"]))
    except OSError as error:
        with immediate(connection):
            connection.execute(
                "UPDATE copies SET note=? WHERE slug=?",
                (f"gc failed: {error}", slug),
            )
            record_event(connection, slug, "gc-failed", str(error))
        return False, str(error)
    with immediate(connection):
        connection.execute(
            "UPDATE copies SET state='deleted', deleted_at=?, updated_at=? WHERE slug=?",
            (now, now, slug),
        )
        record_event(connection, slug, "state", "deleting -> deleted")
    return True, None


def legacy_lock_root() -> Path:
    if os.name == "nt":
        local = os.environ.get("LOCALAPPDATA")
        base = Path(local) if local else Path.home() / "AppData" / "Local"
        return base / "VeloxDev" / "locks"
    runtime = os.environ.get("XDG_RUNTIME_DIR")
    return (Path(runtime) if runtime else Path.home() / ".cache") / "veloxdev-locks"


def connection_from(args: argparse.Namespace) -> sqlite3.Connection:
    return connect(resolve_db_path(getattr(args, "db", None)))


def emit(payload: dict, as_json: bool, human: str | None = None) -> None:
    if as_json:
        print(json.dumps(payload, ensure_ascii=False, indent=2))
    elif human is not None:
        print(human)
    else:
        for key, value in payload.items():
            print(f"{key}: {value}")


def command_acquire(args: argparse.Namespace) -> int:
    owner = require_owner(args.owner)
    connection = connection_from(args)
    acquire(connection, args.scope, owner, args.ttl, args.note, args.wait)
    scopes = sorted({normalize_scope(scope) for scope in args.scope})
    emit(
        {
            "acquired": True,
            "owner": owner,
            "scopes": ", ".join(scopes),
            "ttl_minutes": args.ttl,
        },
        args.json,
    )
    return 0


def command_renew(args: argparse.Namespace) -> int:
    owner = require_owner(args.owner)
    connection = connection_from(args)
    expiry = renew(connection, args.scope, owner, args.ttl)
    scopes = sorted({normalize_scope(scope) for scope in args.scope})
    emit(
        {
            "renewed": True,
            "owner": owner,
            "scopes": ", ".join(scopes),
            "expires_at": iso(expiry),
        },
        args.json,
    )
    return 0


def command_release(args: argparse.Namespace) -> int:
    owner = require_owner(args.owner)
    connection = connection_from(args)
    release(connection, args.scope, owner, args.force)
    scopes = sorted({normalize_scope(scope) for scope in args.scope})
    emit({"released": True, "owner": owner, "scopes": ", ".join(scopes)}, args.json)
    return 0


def command_status(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    rows = connection.execute("SELECT * FROM locks ORDER BY scope").fetchall()
    payload = {
        "db": str(resolve_db_path(args.db)),
        "locks": [
            {
                **row_dict(row),
                "remaining_seconds": expires_remaining(row["expires_at"]),
            }
            for row in rows
        ],
    }
    if args.json:
        print(json.dumps(payload, ensure_ascii=False, indent=2))
        return 0
    if not rows:
        print(f"no locks in {payload['db']}")
        return 0
    for lock in payload["locks"]:
        remaining = lock["remaining_seconds"]
        remaining_text = "expired" if remaining == 0 else f"{remaining}s"
        print(
            f"{lock['scope']:<24} {lock['owner']:<24} "
            f"{remaining_text:>8}  {lock['note']}"
        )
    return 0


def command_prune(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    now = utcnow()
    now_iso = iso(now)
    expired = connection.execute(
        "SELECT COUNT(*) FROM locks WHERE expires_at <= ?", (now_iso,)
    ).fetchone()[0]
    event_cutoff = iso(now - timedelta(days=args.events_days))
    old_events = connection.execute(
        "SELECT COUNT(*) FROM copy_events WHERE at < ?", (event_cutoff,)
    ).fetchone()[0]
    tombstone_cutoff = iso(now - timedelta(days=args.deleted_days))
    old_tombstones = connection.execute(
        "SELECT COUNT(*) FROM copies WHERE state='deleted' AND deleted_at < ?",
        (tombstone_cutoff,),
    ).fetchone()[0]
    if args.apply:
        with immediate(connection):
            connection.execute("DELETE FROM locks WHERE expires_at <= ?", (now_iso,))
            connection.execute("DELETE FROM copy_events WHERE at < ?", (event_cutoff,))
            connection.execute(
                "DELETE FROM copies WHERE state='deleted' AND deleted_at < ?",
                (tombstone_cutoff,),
            )
    emit(
        {
            "applied": bool(args.apply),
            "expired_locks": expired,
            "old_events": old_events,
            "old_tombstones": old_tombstones,
        },
        args.json,
    )
    return 0


def command_migrate(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    root = Path(args.legacy_root).expanduser() if args.legacy_root else legacy_lock_root()
    imported = 0
    skipped = 0
    imported_dirs: list[Path] = []
    if root.is_dir():
        for directory in sorted(root.iterdir()):
            if not directory.is_dir() or ".stale-" in directory.name:
                continue
            try:
                record = json.loads((directory / "owner.json").read_text(encoding="utf-8"))
            except (OSError, ValueError):
                skipped += 1
                continue
            scope = record.get("scope") or directory.name
            try:
                normalize_scope(scope)
            except CoordError:
                skipped += 1
                continue
            expires_at = record.get("expires_at")
            if not isinstance(expires_at, str):
                skipped += 1
                continue
            try:
                parse_iso(expires_at)
            except ValueError:
                skipped += 1
                continue
            with immediate(connection):
                changed = connection.execute(
                    "INSERT OR IGNORE INTO locks(scope, owner, host, pid, note, "
                    "acquired_at, heartbeat_at, expires_at) VALUES(?,?,?,?,?,?,?,?)",
                    (
                        scope,
                        str(record.get("owner", "unknown")),
                        str(record.get("host", "")),
                        record.get("pid"),
                        str(record.get("note", "")),
                        str(record.get("acquired_at", expires_at)),
                        str(record.get("heartbeat_at", expires_at)),
                        expires_at,
                    ),
                ).rowcount
            if changed == 1:
                imported += 1
                imported_dirs.append(directory)
    if args.remove:
        for directory in imported_dirs:
            try:
                remove_tree(directory)
            except OSError:
                continue
    emit(
        {
            "legacy_root": str(root),
            "imported": imported,
            "skipped": skipped,
            "removed": bool(args.remove),
        },
        args.json,
    )
    return 0


def command_doctor(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    quick = connection.execute("PRAGMA quick_check").fetchone()[0]
    rows = connection.execute(
        "SELECT * FROM copies WHERE state != 'deleted'"
    ).fetchall()
    missing = [row["slug"] for row in rows if not Path(row["path"]).is_dir()]
    deleting = connection.execute(
        "SELECT * FROM copies WHERE state='deleting'"
    ).fetchall()
    fixed = 0
    if args.fix:
        with immediate(connection):
            for row in deleting:
                if Path(row["path"]).is_dir():
                    continue
                now = iso(utcnow())
                connection.execute(
                    "UPDATE copies SET state='deleted', deleted_at=?, updated_at=? WHERE slug=?",
                    (now, now, row["slug"]),
                )
                record_event(connection, row["slug"], "doctor", "deleting -> deleted")
                fixed += 1
    payload = {
        "quick_check": quick,
        "missing_paths": missing,
        "deleting": [row["slug"] for row in deleting],
        "fixed": fixed,
    }
    if args.json:
        print(json.dumps(payload, ensure_ascii=False, indent=2))
    else:
        print(f"quick_check: {quick}")
        print(f"missing paths: {', '.join(missing) if missing else 'none'}")
        print(f"deleting: {', '.join(payload['deleting']) if payload['deleting'] else 'none'}")
        if fixed:
            print(f"fixed: {fixed}")
    return 0


def command_copy_add(args: argparse.Namespace) -> int:
    root = repo_root_for_copies(Path.cwd())
    connection = connect(resolve_db_path(args.db))
    session = require_owner(args.session)
    row = add_copy(
        connection, root, args.slug, args.path, session,
        "active", args.note, require_marker=True,
    )
    emit(copy_view(connection, row), args.json, f"registered {row['slug']} at {row['path']}")
    return 0


def command_copy_adopt(args: argparse.Namespace) -> int:
    root = repo_root_for_copies(Path.cwd())
    connection = connect(resolve_db_path(args.db))
    session = require_owner(args.session)
    row = add_copy(
        connection, root, args.slug, args.path, session,
        args.state, args.note, require_marker=False,
    )
    emit(copy_view(connection, row), args.json, f"adopted {row['slug']} as {row['state']}")
    return 0


def command_copy_list(args: argparse.Namespace) -> int:
    connection = connect(resolve_db_path(args.db))
    states = None if args.state == "all" else [args.state] if args.state else [
        "active", "merged", "abandoned", "deleting"
    ]
    rows = copy_rows(connection, states)
    views = [copy_view(connection, row) for row in rows]
    if args.json:
        print(json.dumps({"copies": views}, ensure_ascii=False, indent=2))
        return 0
    if not views:
        print("no registered copies")
        return 0
    for view in views:
        live = "yes" if view["lock_live"] else "expired" if view["lock_expired"] else "no"
        print(
            f"{view['slug']:<32} {view['state']:<10} {live:<8} "
            f"{view['lock_owner'] or '-':<24} {view['note']}"
        )
        print(f"    {view['path']}  ({'exists' if view['path_exists'] else 'missing'})")
    return 0


def command_copy_show(args: argparse.Namespace) -> int:
    connection = connect(resolve_db_path(args.db))
    row = get_copy(connection, args.slug)
    view = copy_view(connection, row)
    view["events"] = copy_events(connection, args.slug)
    if args.json:
        print(json.dumps(view, ensure_ascii=False, indent=2))
        return 0
    print(f"slug: {view['slug']}")
    print(f"path: {view['path']} ({'exists' if view['path_exists'] else 'missing'})")
    print(f"state: {view['state']}")
    print(f"session: {view['session']}")
    print(f"note: {view['note']}")
    print(f"lock: {view['lock_owner'] or '-'} until {view['lock_expires_at'] or '-'}")
    for event in view["events"]:
        print(f"  {event['at']} {event['kind']} {event['detail']}")
    return 0


def command_copy_set_state(args: argparse.Namespace) -> int:
    connection = connect(resolve_db_path(args.db))
    row = set_copy_state(connection, args.slug, args.state, args.note)
    emit(copy_view(connection, row), args.json, f"{args.slug}: {row['state']}")
    return 0


def command_copy_scan(args: argparse.Namespace) -> int:
    root = repo_root_for_copies(Path.cwd())
    connection = connect(resolve_db_path(args.db))
    registered = {
        os.path.normcase(row["path"]): row
        for row in connection.execute("SELECT * FROM copies").fetchall()
    }
    unregistered: list[dict] = []
    unmarked: list[dict] = []
    present: set[str] = set()
    for directory in sorted(root.parent.iterdir()):
        if not directory.is_dir() or not directory.name.startswith(COPY_PREFIX):
            continue
        key = os.path.normcase(str(directory.resolve()))
        present.add(key)
        marker = directory / BASE_MARKER
        if key in registered:
            continue
        item = {"slug": directory.name[len(COPY_PREFIX):], "path": str(directory)}
        (unregistered if marker.is_file() else unmarked).append(item)
    missing = [
        {"slug": row["slug"], "path": row["path"]}
        for key, row in registered.items()
        if row["state"] != "deleted" and key not in present
    ]
    payload = {
        "unregistered": unregistered,
        "unmarked": unmarked,
        "missing": missing,
    }
    if args.json:
        print(json.dumps(payload, ensure_ascii=False, indent=2))
        return 0
    for title, items in (
        ("unregistered (has base marker)", unregistered),
        ("unmarked (no base marker)", unmarked),
        ("missing (registered, path gone)", missing),
    ):
        print(f"{title}: {len(items)}")
        for item in items:
            print(f"  {item['slug']:<32} {item['path']}")
    return 0


def command_copy_gc(args: argparse.Namespace) -> int:
    root = repo_root_for_copies(Path.cwd())
    connection = connect(resolve_db_path(args.db))
    candidates = gc_candidates(connection, args.older_than)
    deleted = 0
    failed = 0
    report = []
    for row in candidates:
        lock = copy_lock_row(connection, row["slug"])
        if lock is not None and parse_iso(lock["expires_at"]) > utcnow():
            continue
        reasons = verify_deletable(root, row, args.force)
        size = directory_size(Path(row["path"])) if args.size and Path(row["path"]).is_dir() else None
        item = {
            "slug": row["slug"],
            "state": row["state"],
            "path": row["path"],
            "deletable": not reasons,
            "reasons": reasons,
            "bytes": size,
        }
        report.append(item)
        if reasons:
            failed += 1
            continue
        if not args.apply:
            continue
        ok, error = delete_copy(connection, row)
        if ok:
            deleted += 1
        else:
            failed += 1
            item["deletable"] = False
            item["reasons"].append(error or "delete failed")
    payload = {
        "applied": bool(args.apply),
        "candidates": report,
        "deleted": deleted,
        "failed": failed,
    }
    if args.json:
        print(json.dumps(payload, ensure_ascii=False, indent=2))
        return 0 if failed == 0 else 1
    if not report:
        print("no deletable copies")
        return 0
    for item in report:
        size = f" {format_size(item['bytes'])}" if item["bytes"] is not None else ""
        verdict = "delete" if item["deletable"] else "refuse: " + "; ".join(item["reasons"])
        print(f"{item['slug']:<32} {item['state']:<10}{size}  {verdict}")
    if args.apply:
        print(f"deleted: {deleted}, failed: {failed}")
    else:
        print("dry run; pass --apply to delete")
    return 0 if failed == 0 else 1



def temp_path(repo_root: Path, raw: str) -> Path:
    path = Path(raw).expanduser()
    if not path.is_absolute():
        path = repo_root / path
    resolved = path.resolve()
    root = repo_root.resolve()
    try:
        resolved.relative_to(root)
    except ValueError as error:
        raise CoordError(f"temp directory must be inside the repository: {resolved}") from error
    if resolved == root or resolved == (root / '.git'):
        raise CoordError(f"refusing to register the repository root or .git: {resolved}")
    return resolved


def temp_ignored(repo_root: Path, path: Path) -> bool:
    relative = path.resolve().relative_to(repo_root.resolve()).as_posix()
    # Directory patterns in .gitignore end with "/"; check both forms so a
    # registered-but-cleaned directory still reports as ignored.
    for candidate in (relative + "/", relative):
        if run_git(repo_root, "check-ignore", "-q", candidate).returncode == 0:
            return True
    return False


def temp_rows(connection: sqlite3.Connection) -> list[sqlite3.Row]:
    return connection.execute("SELECT * FROM temp_dirs ORDER BY path").fetchall()


def temp_view(repo_root: Path, row: sqlite3.Row) -> dict:
    path = (repo_root / row["path"]).resolve()
    return {
        "path": row["path"],
        "absolute": str(path),
        "note": row["note"],
        "exists": path.exists(),
        "ignored": temp_ignored(repo_root, path),
        "created_at": row["created_at"],
        "updated_at": row["updated_at"],
    }


def command_temp_add(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    repo_root = repo_root_for_copies(Path.cwd())
    path = temp_path(repo_root, args.path)
    if path == repo_root or path == repo_root / ".git":
        raise CoordError("refusing to register the repository root or .git")
    if not temp_ignored(repo_root, path):
        raise CoordError(f"{path} is not ignored by git; add it to .gitignore first")
    path.mkdir(parents=True, exist_ok=True)
    now = iso(utcnow())
    connection.execute(
        """INSERT INTO temp_dirs(path, note, created_at, updated_at) VALUES(?,?,?,?)
           ON CONFLICT(path) DO UPDATE SET note=excluded.note, updated_at=excluded.updated_at""",
        (path.relative_to(repo_root).as_posix(), args.note, now, now),
    )
    row = connection.execute("SELECT * FROM temp_dirs WHERE path=?", (path.relative_to(repo_root).as_posix(),)).fetchone()
    emit({"ok": True, "temp": temp_view(repo_root, row)}, args.json)
    return 0


def command_temp_list(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    repo_root = repo_root_for_copies(Path.cwd())
    rows = [temp_view(repo_root, row) for row in temp_rows(connection)]
    if args.json:
        emit({"ok": True, "temps": rows}, True)
        return 0
    if not rows:
        print("no temp directories registered")
        return 0
    for item in rows:
        flags = ("exists" if item["exists"] else "missing") + (", ignored" if item["ignored"] else ", NOT ignored")
        print(f"{item['path']:<40} {flags}")
        if item["note"]:
            print(f"  {item['note']}")
    return 0


def command_temp_check(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    repo_root = repo_root_for_copies(Path.cwd())
    rows = [temp_view(repo_root, row) for row in temp_rows(connection)]
    if args.path:
        wanted = temp_path(repo_root, args.path).relative_to(repo_root).as_posix()
        rows = [row for row in rows if row["path"] == wanted]
    bad = [row for row in rows if not row["ignored"]]
    if args.json:
        emit({"ok": not bad, "temps": rows, "not_ignored": [row["path"] for row in bad]}, True)
    else:
        for row in rows:
            print(f"{row['path']}: {'ignored' if row['ignored'] else 'NOT IGNORED'}")
    return 0 if not bad else 1


def command_temp_clean(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    repo_root = repo_root_for_copies(Path.cwd())
    rows = temp_rows(connection)
    if not args.all:
        if not args.path:
            raise CoordError("pass --path <dir> or --all")
        wanted = temp_path(repo_root, args.path).relative_to(repo_root).as_posix()
        rows = [row for row in rows if row["path"] == wanted]
    removed = []
    for row in rows:
        path = (repo_root / row["path"]).resolve()
        if path.exists():
            remove_tree(path)
            removed.append(row["path"])
    emit({"ok": True, "removed": removed}, args.json)
    if not args.json:
        print(f"removed {len(removed)} temp directories")
    return 0


def command_temp_remove(args: argparse.Namespace) -> int:
    connection = connection_from(args)
    repo_root = repo_root_for_copies(Path.cwd())
    path = temp_path(repo_root, args.path).relative_to(repo_root).as_posix()
    connection.execute("DELETE FROM temp_dirs WHERE path=?", (path,))
    emit({"ok": True, "removed": path}, args.json)
    return 0


def add_common(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--db", default=None, help=f"database path (default: ${DB_ENV})")
    parser.add_argument("--json", action="store_true")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="VeloxDev cross-session coordination")
    sub = parser.add_subparsers(dest="command", required=True)

    acquire_parser = sub.add_parser("acquire", help="acquire one or more scopes")
    add_common(acquire_parser)
    acquire_parser.add_argument("--owner", default=None)
    acquire_parser.add_argument("--scope", action="append", required=True)
    acquire_parser.add_argument("--ttl", type=float, default=DEFAULT_TTL_MINUTES)
    acquire_parser.add_argument("--wait", type=float, default=DEFAULT_WAIT_SECONDS)
    acquire_parser.add_argument("--note", default=None)
    acquire_parser.set_defaults(handler=command_acquire)

    renew_parser = sub.add_parser("renew", help="extend leases held by this owner")
    add_common(renew_parser)
    renew_parser.add_argument("--owner", default=None)
    renew_parser.add_argument("--scope", action="append", required=True)
    renew_parser.add_argument("--ttl", type=float, default=DEFAULT_TTL_MINUTES)
    renew_parser.set_defaults(handler=command_renew)

    release_parser = sub.add_parser("release", help="release scopes held by this owner")
    add_common(release_parser)
    release_parser.add_argument("--owner", default=None)
    release_parser.add_argument("--scope", action="append", required=True)
    release_parser.add_argument("--force", action="store_true")
    release_parser.set_defaults(handler=command_release)

    status_parser = sub.add_parser("status", help="show every lease on this machine")
    add_common(status_parser)
    status_parser.set_defaults(handler=command_status)

    prune_parser = sub.add_parser("prune", help="drop expired leases and old history")
    add_common(prune_parser)
    prune_parser.add_argument("--apply", action="store_true")
    prune_parser.add_argument("--events-days", type=float, default=90.0)
    prune_parser.add_argument("--deleted-days", type=float, default=90.0)
    prune_parser.set_defaults(handler=command_prune)

    migrate_parser = sub.add_parser("migrate", help="import legacy directory leases")
    add_common(migrate_parser)
    migrate_parser.add_argument("--legacy-root", default=None)
    migrate_parser.add_argument("--remove", action="store_true")
    migrate_parser.set_defaults(handler=command_migrate)

    doctor_parser = sub.add_parser("doctor", help="reconcile database and disk")
    add_common(doctor_parser)
    doctor_parser.add_argument("--fix", action="store_true")
    doctor_parser.set_defaults(handler=command_doctor)

    copy_parser = sub.add_parser("copy", help="differential-copy registry")
    copy_sub = copy_parser.add_subparsers(dest="copy_command", required=True)

    add_parser = copy_sub.add_parser("add", help="register a new diff copy")
    add_common(add_parser)
    add_parser.add_argument("--slug", required=True)
    add_parser.add_argument("--path", default=None)
    add_parser.add_argument("--session", default=None)
    add_parser.add_argument("--note", default="")
    add_parser.set_defaults(handler=command_copy_add)

    adopt_parser = copy_sub.add_parser("adopt", help="register a pre-existing copy")
    add_common(adopt_parser)
    adopt_parser.add_argument("--slug", required=True)
    adopt_parser.add_argument("--path", default=None)
    adopt_parser.add_argument("--session", default=None)
    adopt_parser.add_argument("--state", default="active", choices=["active", "merged", "abandoned"])
    adopt_parser.add_argument("--note", default="")
    adopt_parser.set_defaults(handler=command_copy_adopt)

    list_parser = copy_sub.add_parser("list", help="list registered copies")
    add_common(list_parser)
    list_parser.add_argument(
        "--state", default=None,
        choices=["active", "merged", "abandoned", "deleting", "deleted", "all"],
    )
    list_parser.set_defaults(handler=command_copy_list)

    show_parser = copy_sub.add_parser("show", help="show one copy and its history")
    add_common(show_parser)
    show_parser.add_argument("slug")
    show_parser.set_defaults(handler=command_copy_show)

    state_parser = copy_sub.add_parser("set-state", help="move a copy through its lifecycle")
    add_common(state_parser)
    state_parser.add_argument("slug")
    state_parser.add_argument("state", choices=list(COPY_STATES))
    state_parser.add_argument("--note", default=None)
    state_parser.set_defaults(handler=command_copy_set_state)

    scan_parser = copy_sub.add_parser("scan", help="find copies the registry does not know")
    add_common(scan_parser)
    scan_parser.set_defaults(handler=command_copy_scan)

    gc_parser = copy_sub.add_parser("gc", help="report or delete finished copies")
    add_common(gc_parser)
    gc_parser.add_argument("--apply", action="store_true")
    gc_parser.add_argument("--older-than", type=float, default=None, metavar="DAYS")
    gc_parser.add_argument("--force", action="store_true")
    gc_parser.add_argument("--size", action="store_true")
    gc_parser.set_defaults(handler=command_copy_gc)


    temp_parser = sub.add_parser("temp", help="local temp directory registry")
    temp_sub = temp_parser.add_subparsers(dest="temp_command", required=True)

    temp_add = temp_sub.add_parser("add", help="register a temp directory and create it")
    add_common(temp_add)
    temp_add.add_argument("--path", required=True)
    temp_add.add_argument("--note", default="")
    temp_add.set_defaults(handler=command_temp_add)

    temp_list = temp_sub.add_parser("list", help="list registered temp directories")
    add_common(temp_list)
    temp_list.set_defaults(handler=command_temp_list)

    temp_check = temp_sub.add_parser("check", help="check registered directories are gitignored")
    add_common(temp_check)
    temp_check.add_argument("--path", default=None)
    temp_check.set_defaults(handler=command_temp_check)

    temp_clean = temp_sub.add_parser("clean", help="delete registered temp directories")
    add_common(temp_clean)
    temp_clean.add_argument("--path", default=None)
    temp_clean.add_argument("--all", action="store_true")
    temp_clean.set_defaults(handler=command_temp_clean)

    temp_remove = temp_sub.add_parser("remove", help="unregister a temp directory without deleting it")
    add_common(temp_remove)
    temp_remove.add_argument("--path", required=True)
    temp_remove.set_defaults(handler=command_temp_remove)

    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    try:
        return args.handler(args)
    except Held as error:
        emit(
            {"ok": False, "scope": error.scope, "detail": error.detail},
            getattr(args, "json", False),
        )
        return 1
    except CoordError as error:
        emit({"ok": False, "error": str(error)}, getattr(args, "json", False))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())

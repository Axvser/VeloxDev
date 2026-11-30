from __future__ import annotations

import json
import multiprocessing
import os
import subprocess
import sys
import tempfile
import unittest
from datetime import timedelta
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import coord


def init_git(path: Path) -> str:
    path.mkdir(parents=True, exist_ok=True)
    subprocess.run(["git", "-C", str(path), "init", "-q"], check=True)
    subprocess.run(["git", "-C", str(path), "config", "user.email", "coord@example.com"], check=True)
    subprocess.run(["git", "-C", str(path), "config", "user.name", "Coord Tests"], check=True)
    (path / "file.txt").write_text("baseline\n", encoding="utf-8")
    subprocess.run(["git", "-C", str(path), "add", "-A"], check=True)
    subprocess.run(["git", "-C", str(path), "commit", "-q", "-m", "base"], check=True)
    result = subprocess.run(
        ["git", "-C", str(path), "rev-parse", "HEAD"],
        capture_output=True, text=True, check=True,
    )
    return result.stdout.strip()


def race_worker(db_path: str, owner: str, queue) -> None:
    connection = coord.connect(Path(db_path))
    try:
        coord.acquire(connection, ["module:race"], owner, 20, None, 0)
    except coord.CoordError:
        queue.put(0)
    else:
        queue.put(1)
    finally:
        connection.close()


class LeaseTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(self.tmp.cleanup)
        self.db = Path(self.tmp.name) / "coord.db"
        self.connection = coord.connect(self.db)
        self.addCleanup(self.connection.close)

    def test_multi_scope_is_all_or_nothing(self) -> None:
        coord.acquire(self.connection, ["module:a"], "A", 20, None, 0)
        with self.assertRaises(coord.Held):
            coord.acquire(self.connection, ["module:a", "module:b"], "B", 20, None, 0)
        self.assertIsNone(
            self.connection.execute("SELECT * FROM locks WHERE scope='module:b'").fetchone()
        )

    def test_reentrant_acquire_does_not_shorten_the_lease(self) -> None:
        first = coord.acquire(self.connection, ["module:a"], "A", 60, None, 0)
        second = coord.acquire(self.connection, ["module:a"], "A", 1, None, 0)
        self.assertEqual(first, second)

    def test_expired_lease_is_taken_over(self) -> None:
        expired = coord.iso(coord.utcnow() - timedelta(minutes=1))
        self.connection.execute(
            "INSERT INTO locks(scope, owner, host, pid, note, acquired_at, heartbeat_at, expires_at) "
            "VALUES(?,?,?,?,?,?,?,?)",
            ("module:x", "dead", "host", 1, "", expired, expired, expired),
        )
        coord.acquire(self.connection, ["module:x"], "B", 20, None, 0)
        row = self.connection.execute("SELECT * FROM locks WHERE scope='module:x'").fetchone()
        self.assertEqual(row["owner"], "B")

    def test_renew_rejects_another_owner(self) -> None:
        coord.acquire(self.connection, ["module:a"], "A", 20, None, 0)
        with self.assertRaises(coord.CoordError):
            coord.renew(self.connection, ["module:a"], "B", 20)

    def test_release_requires_force_for_another_owner(self) -> None:
        coord.acquire(self.connection, ["module:a"], "A", 20, None, 0)
        with self.assertRaises(coord.CoordError):
            coord.release(self.connection, ["module:a"], "B", force=False)
        coord.release(self.connection, ["module:a"], "B", force=True)
        self.assertIsNone(
            self.connection.execute("SELECT * FROM locks WHERE scope='module:a'").fetchone()
        )

    def test_concurrent_acquire_has_exactly_one_winner(self) -> None:
        context = multiprocessing.get_context("spawn")
        queue = context.Queue()
        workers = [
            context.Process(target=race_worker, args=(str(self.db), f"owner-{index}", queue))
            for index in range(6)
        ]
        for worker in workers:
            worker.start()
        for worker in workers:
            worker.join(30)
        results = [queue.get(timeout=5) for _ in workers]
        self.assertEqual(sum(results), 1)

    def test_prune_reports_and_removes_expired_leases(self) -> None:
        expired = coord.iso(coord.utcnow() - timedelta(minutes=1))
        self.connection.execute(
            "INSERT INTO locks(scope, owner, host, pid, note, acquired_at, heartbeat_at, expires_at) "
            "VALUES(?,?,?,?,?,?,?,?)",
            ("module:old", "dead", "host", 1, "", expired, expired, expired),
        )
        args = coord.argparse.Namespace(
            db=str(self.db), json=True, apply=True, events_days=90.0, deleted_days=90.0,
        )
        coord.command_prune(args)
        self.assertIsNone(
            self.connection.execute("SELECT * FROM locks WHERE scope='module:old'").fetchone()
        )


class CopyTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(self.tmp.cleanup)
        self.base = Path(self.tmp.name)
        self.repo = self.base / "VeloxDev"
        self.repo_sha = init_git(self.repo)
        self.copy = self.base / "VeloxDev-demo"
        self.copy_sha = init_git(self.copy)
        marker = self.copy / coord.BASE_MARKER
        marker.write_text(
            json.dumps({"parent": self.copy_sha, "parent_root": str(self.repo)}),
            encoding="utf-8",
        )
        self.db = self.repo / ".veloxdev" / "coord.db"
        self.connection = coord.connect(self.db)
        self.addCleanup(self.connection.close)

    def register(self) -> coord.sqlite3.Row:
        return coord.add_copy(
            self.connection, self.repo, "demo", str(self.copy), "s-test", "active", "", True
        )

    def test_state_machine_rejects_illegal_moves(self) -> None:
        self.register()
        coord.set_copy_state(self.connection, "demo", "merged", None)
        with self.assertRaises(coord.CoordError):
            coord.set_copy_state(self.connection, "demo", "active", None)
        with self.assertRaises(coord.CoordError):
            coord.set_copy_state(self.connection, "demo", "deleted", None)

    def test_gc_refuses_a_dirty_worktree(self) -> None:
        self.register()
        coord.set_copy_state(self.connection, "demo", "merged", None)
        row = coord.get_copy(self.connection, "demo")
        self.assertEqual(coord.verify_deletable(self.repo, row, force=False), [])
        (self.copy / "dirty.txt").write_text("unmerged\n", encoding="utf-8")
        reasons = coord.verify_deletable(self.repo, row, force=False)
        self.assertTrue(any("dirty" in reason for reason in reasons))

    def test_gc_refuses_commits_after_the_baseline(self) -> None:
        self.register()
        coord.set_copy_state(self.connection, "demo", "merged", None)
        (self.copy / "file.txt").write_text("changed\n", encoding="utf-8")
        subprocess.run(["git", "-C", str(self.copy), "add", "-A"], check=True)
        subprocess.run(["git", "-C", str(self.copy), "commit", "-q", "-m", "work"], check=True)
        row = coord.get_copy(self.connection, "demo")
        reasons = coord.verify_deletable(self.repo, row, force=False)
        self.assertTrue(any("after the baseline" in reason for reason in reasons))

    def test_gc_falls_back_to_the_copy_root_commit(self) -> None:
        (self.copy / coord.BASE_MARKER).write_text(
            json.dumps({"parent": self.repo_sha, "parent_root": str(self.repo)}),
            encoding="utf-8",
        )
        self.register()
        coord.set_copy_state(self.connection, "demo", "merged", None)
        row = coord.get_copy(self.connection, "demo")
        self.assertEqual(coord.verify_deletable(self.repo, row, force=False), [])

    def test_gc_deletes_a_clean_merged_copy(self) -> None:
        self.register()
        coord.set_copy_state(self.connection, "demo", "merged", None)
        row = coord.get_copy(self.connection, "demo")
        ok, error = coord.delete_copy(self.connection, row)
        self.assertTrue(ok, error)
        self.assertFalse(self.copy.exists())
        self.assertEqual(coord.get_copy(self.connection, "demo")["state"], "deleted")

    def test_copy_path_must_be_a_sibling_with_the_expected_name(self) -> None:
        wrong = self.base / "elsewhere"
        init_git(wrong)
        with self.assertRaises(coord.CoordError):
            coord.add_copy(
                self.connection, self.repo, "demo", str(wrong), "s-test", "active", "", False
            )


class ResolutionTests(unittest.TestCase):
    def test_db_resolves_through_the_copy_marker(self) -> None:
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory:
            base = Path(directory)
            main = base / "VeloxDev"
            init_git(main)
            copy = base / "VeloxDev-copy"
            init_git(copy)
            (copy / coord.BASE_MARKER).write_text(
                json.dumps(
                    {
                        "parent_root": str(main),
                        "coord_db": str(main / coord.STATE_DIR / coord.DB_NAME),
                    }
                ),
                encoding="utf-8",
            )
            previous = os.environ.pop(coord.DB_ENV, None)
            try:
                resolved = coord.resolve_db_path(None, copy)
                self.assertEqual(resolved, (main / coord.STATE_DIR / coord.DB_NAME).resolve())
                with self.assertRaises(coord.CoordError):
                    coord.repo_root_for_copies(copy)
            finally:
                if previous is not None:
                    os.environ[coord.DB_ENV] = previous


if __name__ == "__main__":
    unittest.main()

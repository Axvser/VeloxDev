# Pitfalls — runtime

## A task call says it is busy

**Symptom:** `Task '<id>' is open by another writer.`

**Cause:** Another worker or CLI command holds `<task>/.lock`.

**Fix:** Use the task from one writer at a time. Call `CloseTask(taskId, save)` from the owner, or delete the
stale task after confirming its worker is gone.

## A task is faulted

**Symptom:** `Task '<id>' is faulted after repeated worker failures; retry after <time> or call ResetTask.`

**Cause:** The worker crashed or exceeded the call timeout `--task-max-failures` times (default `3`); the
router backs off for 30 seconds.

**Fix:** Inspect `DescribeTask(taskId)` for the faulted state and failure count, read
`tasks/<id>/runs/worker.log` for the last error, then call `ResetTask(taskId)`. The on-disk `source/` is
unchanged; unsaved edits are gone.

## The worker did not start

**Symptom:** `CreateTask` works, but the first task-scoped call fails with `The worker failed to start: ...`.

**Cause:** The task's archive, manifest or assembly copy is invalid; the worker reports a different surface
hash; or the task lock is held elsewhere.

**Fix:** Run `WorkspaceInfo` and `DescribeTask`. Check `tasks/<id>/source/` and
`tasks/<id>/runs/worker.log` (the failure message includes the worker's stderr when it exited). When building
from source, rebuild the CLI and worker from the same commit.

## An imported type is missing

**Symptom:** `CreateNode` cannot find a type, or deserialization fails.

**Cause:** The assembly was not imported, was not listed by the source manifest, or was rejected by trust.

**Fix:** Close the worker (`CloseTask`), then call `ImportTaskResources` with the assembly (or `veloxdev task
import`); the next task call opens a fresh snapshot. Verify `--plugin-allowlist` / `--plugin-signer` accepts
the file. The manifest must be beside the archive or supplied explicitly. `ListCreatableTypes` shows the
types the worker can create.

## Change to `source/lib` is not visible

**Symptom:** The worker still uses the old assembly, and reopening the task fails with `The task resource
'...' changed on disk; re-import it before opening the task.`

**Cause:** The worker loads `runtime/<openId>/`, a snapshot taken when the task opened; the stored hashes
reject a mutated `source/`.

**Fix:** Close the task, re-import the resource with `ImportTaskResources` (or `veloxdev task import`), then
call a task tool again. Do not overwrite files under `source/` by hand.

## Unsaved edits disappeared

**Symptom:** After a crash or `CloseTask(save=false)`, the graph is the last saved revision.

**Cause:** Editing is in the worker's memory; only `SaveArchive` writes `source/workflow.vxwf`.

**Fix:** Call `SaveArchive(taskId)` before closing. Idle eviction saves by default; a crash cannot.

## The MCP client sees an old tool list

**Symptom:** A tool added or removed on the host is missing or still advertised.

**Cause:** MCP clients cache `tools/list`; the task surface is static by design and changes only with host
flags.

**Fix:** Restart the MCP connection. A worker built with a different surface hash is rejected.

## A node call hangs or kills the worker

**Symptom:** The call times out or the task becomes faulted; other tasks keep working.

**Cause:** Node code in the worker looped, exited, or crashed.

**Fix:** The router kills the worker tree and counts the failure; after `--task-max-failures` failures the
task is faulted until `ResetTask`. Inspect `tasks/<id>/runs/worker.log`. Node code must not call
`Environment.Exit` or write to stdout.

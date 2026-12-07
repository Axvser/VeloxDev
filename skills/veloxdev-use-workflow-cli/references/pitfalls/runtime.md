# Pitfalls — runtime

## A task call says it is busy

**Symptom:** `Task '<id>' is open by another writer.`

**Cause:** Another worker holds `<task>/.lock`.

**Fix:** Use the same task from one writer at a time. Call `CloseTask(taskId, save)` from the owner, or delete the
stale task after confirming its worker is gone.

## A task is faulted

**Symptom:** calls fail with a retry time after repeated worker failures.

**Cause:** The worker crashed or exceeded the call timeout enough times to trip the circuit breaker.

**Fix:** Inspect `DescribeTask(taskId)` for the last error, then `ResetTask(taskId)`. The on-disk `source/` is
unchanged; unsaved edits are gone.

## The worker did not start

**Symptom:** `CreateTask` works, but the first task-scoped call fails.

**Cause:** The task's archive/manifest/assembly copy is invalid, the runtime returned by the worker has a different
surface hash, or the task lock is held elsewhere.

**Fix:** Run `WorkspaceInfo` and `DescribeTask`. Check `tasks/<id>/source/` and the worker log under `runs/`.
Rebuild the CLI and worker from the same commit.

## An imported type is missing

**Symptom:** `CreateNode` cannot find a type, or deserialization fails.

**Cause:** The assembly was not imported, was not listed by the source manifest, or was rejected by trust.

**Fix:** Use `ImportTaskResources` with the assembly, close and reopen the task. Verify `--plugin-allowlist` /
`--plugin-signer` accepts the file. The manifest must be beside the archive or supplied explicitly.

## Change to `source/lib` is not visible

**Symptom:** the worker still uses the old assembly.

**Cause:** The worker loads `runtime/<openId>/`, a snapshot taken when the task opened.

**Fix:** Close the task, replace/import the resource, then call a task tool again. Never overwrite a loaded DLL in
place on Windows.

## Unsaved edits disappeared

**Symptom:** after a crash or `CloseTask(save=false)`, the graph is the last saved revision.

**Cause:** Editing is in the worker's memory; only `SaveArchive` writes `source/workflow.vxwf`.

**Fix:** Call `SaveArchive(taskId)` before closing. Idle eviction saves by default; a crash cannot.

## The MCP client sees an old tool list

**Symptom:** a tool added or removed on the host is missing or still advertised.

**Cause:** MCP clients cache `tools/list`; the task surface is static by design.

**Fix:** Restart the MCP connection. Do not expect per-task tool lists; the task surface changes only with host
flags, and a worker with a different hash is rejected.

## A node call hangs or kills the worker

**Symptom:** the call times out or the task becomes faulted; other tasks keep working.

**Cause:** node code in the worker looped, exited, or crashed.

**Fix:** The router kills the worker tree and marks the task. Use `ResetTask`; inspect the worker log. Node code
must not call `Environment.Exit` or write to stdout.

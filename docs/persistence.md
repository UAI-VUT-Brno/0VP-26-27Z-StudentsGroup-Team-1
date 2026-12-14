# Task persistence

Tasks survive a restart of the API or its container. They are stored in a JSON file.

## How it works

The file is the single source of truth, so several API instances can share it. Every repository operation:

1. locks the file (see [Locking](#locking)),
2. reads the actual current file on every operation (no timestamp/length cache),
3. runs the operation on them,
4. writes the file back for a write operation, or initializes a missing/recovered file,
5. releases the lock.

After a successful save, `todos.json` contains the complete replacement and the next
cooperating reader sees it. Saving writes `todos.json.tmp` in the same directory,
then renames it over the destination. A failed temporary write or replacement leaves
the previous valid file intact, and subsequent operations reload that file. A failed
save may leave `.tmp`; it is overwritten by the next save and is never read as data.

This is a visibility and complete-replacement guarantee on supported local storage.
There is no explicit disk/directory flush protocol and no verified host or power-loss
durability guarantee. Restart and process-exit tests do not establish crash durability.

The implementation is in `src/UAI.ZeroVP.Data/JsonFile/`:

| Class | Responsibility |
|---|---|
| `JsonFileTodoRepository` | `ITodoRepository` over the file: lock, read, run the operation, write. The operation itself (filter, ordering, all-or-nothing batch, version check) is done by a `TodoCollection` filled with the loaded tasks – the same class `InMemoryTodoRepository` keeps under its lock. When the file is missing or corrupted, the collection starts with `TodoSampleData` if `Todo:SeedSampleData` is `true`. |
| `JsonFileTodoStore` | Reads and writes the file, handles a missing and a corrupted file |
| `JsonFileTodoOptions` | Configuration (`Todo:Storage:FilePath`, lock timeout) |

The registration `AddJsonFileTodoData` in `DataServiceCollectionExtensions` puts it together. Controllers and read-only MCP tools still depend only on `ITodoRepository`.

## File states

The file is checked on every operation, not only at start-up.

| File state | What happens | Log |
|---|---|---|
| Exists and is valid | Tasks are loaded; sample data is **not** added, even if the file holds an empty list | `Debug`: `Loaded N tasks from …` |
| Does not exist | Start from scratch: four sample tasks if `Todo:SeedSampleData` is `true`, otherwise empty. The file is created right away, even by a read, so all instances see the same sample tasks. | `Information`: `Task file … does not exist, starting from scratch.` |
| Corrupted | The file is renamed to `todos.json.corrupt-<UTC timestamp>-<unique ID>` and the API starts from scratch as above | `Error`: `Task file … is corrupted and was moved to …` with the reason |

A file counts as corrupted when it is not valid JSON, is not a list of tasks, contains `null` instead of a task, misses a required field (`id`, `title`, `createdAtUtc`), has `null` in `title`, has an undefined string or numeric `priority`, a negative `version`, a blank title,
inconsistent completion state (`isCompleted` must agree with presence of `completedAtUtc`),
or contains the same `id` twice. Diagnostics identify the task and invalid field.

The corrupted file is moved with a unique name and a non-overwriting move, even for
recoveries at the same clock value. Both originals are retained. The API continues
with backup-and-reset recovery; fail-closed recovery would be a separate policy change.
Inspect and repair backups before restarting if resetting is unacceptable.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Todo:Storage:FilePath` | `data/todos.json` | Path to the file. A relative path is resolved from the application content root. An empty value turns persistence off and the API keeps data in memory only (the behaviour before this change). |
| `Todo:SeedSampleData` | `true` | Add four sample tasks when starting from scratch. |
| `JsonFileTodoOptions.LockTimeout` | 10 s | How long an operation waits for another instance to release the file before it fails with `TimeoutException` (HTTP 500). Set in code only. |

When the API runs locally from this repository, the file is therefore `src/UAI.ZeroVP.API/data/todos.json`. The folder is ignored by Git.

Both settings can be overridden with environment variables, for example in Docker:

    -e Todo__Storage__FilePath=/data/todos.json
    -v uai-zerovp-data:/data

## File format

The file uses the same conventions as the API: camelCase property names, the priority as a string, and dates in ISO 8601 with an offset. It is indented and keeps diacritics as they are, so it can be read and edited by hand.

```json
[
  {
    "id": "f7cb0a24-6f9e-4c54-9b3e-d17843f16b15",
    "userId": "demo",
    "title": "Napsat Dockerfile",
    "description": "Vícefázový build nad SDK a runtime image.",
    "priority": "High",
    "isCompleted": false,
    "dueAtUtc": null,
    "createdAtUtc": "2026-10-25T13:00:58.762722+00:00",
    "completedAtUtc": null,
    "updatedAtUtc": "2026-10-25T13:00:58.762722+00:00",
    "version": 0
  }
]
```

`userId` was added later. A file saved before that has no `userId`; such tasks still load and have `userId: null`.
`version` was added later as well. Tasks without it load with version `0`. Missing `updatedAtUtc` is also allowed;
legacy files and valid empty lists remain supported.

## Tests

Run Linux permission-based failure tests as an unprivileged user; directory permissions
do not deny root writes. This change was executed on Windows; local WSL distributions
have no .NET SDK, and Docker is unavailable on the validation host.

Tests never touch `src/UAI.ZeroVP.API/data/`. The API test factories set `Todo:Storage:FilePath` to an empty value, and the data-layer tests use a temporary folder that is deleted after each test.

| Test class | What it covers |
|---|---|
| `JsonFileTodoStoreTests` | Save and load of all fields, missing file, corrupted file variants, backup of the corrupted file, atomic overwrite |
| `JsonFileTodoRepositoryTests` | Two repositories over one file (= two instances): changes are visible through the other one, concurrent writes lose no task, an update from a stale version in the other instance is rejected, sample data are created once, a failed write leaves the file unchanged, waiting for and timing out on the lock, same-length manual edits with restored timestamps are read and preserved, a file without `version` |
| `JsonFileTodoDataTests` | DI registration; a change is in the file immediately; a host is stopped and a new host on the same file loads the tasks (restart), changes and deletions survive, a corrupted file at start |
| `JsonFileProcessTests` | Real child processes: shared-file additions, stale version rejection, OS lock release after process exit, bounded stdin/stdout coordination |
| `InMemoryTodoRepositoryTests` | The repository starts from the given items and adds nothing itself; versions and conflicts; concurrent readers never see part of a batch |
| `TodoSampleDataTests` | The four sample tasks, and that the registration adds them by default |

## Locking

Several instances (processes) may use the file at the same time, so every operation holds a lock for the whole read–change–write cycle:

- **Between processes**: the lock file `todos.json.lock` next to the data file, opened with `FileShare.None`. While one instance has it open, others cannot open it and retry every 10 ms. The lock file is never deleted; deleting it could let two instances in at once.
- **Inside one process**: a `SemaphoreSlim` in the repository, so concurrent requests of one instance queue up instead of polling the lock file.

Reads hold the lock too, so they never see a file that is being replaced.

## Concurrent changes of one task

Every task has a `version`. A new task has `0`; every successful `UpdateAsync` increases it by one.
`UpdateAsync` compares the version of the changed task with the stored one and writes only when they match,
all inside the lock. Otherwise it throws `TodoConcurrencyException`, and the API answers `409 Conflict`.

Without this, `PUT` and `complete` could lose a change: they read the task in one locked operation
and write it in another, so another request (or instance) could change the task in between, and the later
write would silently overwrite it. The in-memory repository uses the same rule under its own lock.

## Batches

`AddRangeAsync` (used by `POST /api/todos/repeat`) stores all tasks or none. The in-memory repository
checks the whole batch and adds it under one lock, which reads use too, so a concurrent `GET` sees either
the whole batch or none of it.

## External edits and deployment assumptions

The supported model is cooperating processes on one host, on local NTFS (Windows)
or ext4 (Linux), including local Docker volumes with functioning file locks and
same-directory atomic rename. Network filesystems (NFS/SMB), distributed replicas,
and filesystems without these semantics are outside this model. On Linux, .NET
file sharing locks are advisory; do not disable runtime file locking.

Every operation reloads the actual JSON under the existing lock. Equal-length edits
with restored timestamps are visible on the next operation and preserved by unrelated
mutations. For manual editing, stop all instances or acquire the same `.lock` for the
whole edit. An editor that ignores this protocol can race with a write or present
partially written JSON, triggering the backup-and-reset policy. Manual updates of a
task must also advance its version if stale clients should receive a conflict.
Never delete, replace or alias the lock file while processes are running; all
instances must use the same canonical data and lock paths.

The former timestamp/length snapshot cache was removed for correctness. This adds
file parsing and I/O to every operation and can regress latency, especially with
Windows antivirus scanning. See [performance results](api-performance.md).

## Limitations

- Every write rewrites the whole file and all writes of all instances are serialized by one lock.
  The file suits a teaching API with hundreds of tasks, not a large data set; a database would replace it.
- `GET /api/todos` supports paging (`skip`, `take`), but the repository still loads all tasks;
  paging limits the response, not the work of the storage.
- Cancellation is observed before operations and while waiting for locks. Synchronous
  file reads, serialization, writes, and replacement cannot be interrupted by the token;
  once a mutation starts, saving completes without cancellation to keep its outcome clear.
- Only recognized lock contention is retried: Windows sharing/lock violations and Linux
  EAGAIN/EWOULDBLOCK. Other I/O errors propagate immediately. Lock waits honor cancellation.
- `/health` performs a repository read; missing/corrupt storage may be initialized or reset.
  Healthy means that read succeeded, not that future writes, replacement, free disk space,
  backups, limiter behavior, or host/power-loss durability have been verified. Its timeout
  cannot forcibly interrupt synchronous filesystem I/O.
- DELETE is unconditional. PUT's HTTP version is optional, but repository updates always
  compare the version read and increment on success. Repeated completion returns the
  already completed record without saving or advancing its audit time/version.

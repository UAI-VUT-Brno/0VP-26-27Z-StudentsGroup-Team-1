# Task persistence

Tasks survive a restart of the API or its container. They are stored in a JSON file.

## How it works

The file is the single source of truth, so several API instances can share it. Every repository operation:

1. locks the file (see [Locking](#locking)),
2. reads the current tasks from it, unless nothing changed since this instance last used it (see [Snapshot](#snapshot)),
3. runs the operation on them,
4. writes the file back if the operation changed something,
5. releases the lock.

A change is therefore in the file as soon as the request returns, and another instance sees it on its next request. Nothing is lost when the process is killed (`kill -9`, crash), apart from the request that was running at that moment.

The file is written to a temporary file `todos.json.tmp` first, which then replaces `todos.json`. An interrupted write therefore never leaves a half-written `todos.json`.

The implementation is in `src/UAI.ZeroVP.Data/JsonFile/`:

| Class | Responsibility |
|---|---|
| `JsonFileTodoRepository` | `ITodoRepository` over the file: lock, read, run the operation, write. The operation itself (filter, ordering, all-or-nothing batch, version check) is done by a `TodoCollection` filled with the loaded tasks – the same class `InMemoryTodoRepository` keeps under its lock. When the file is missing or corrupted, the collection starts with `TodoSampleData` if `Todo:SeedSampleData` is `true`. |
| `JsonFileTodoStore` | Reads and writes the file, handles a missing and a corrupted file |
| `JsonFileTodoOptions` | Configuration (`Todo:Storage:FilePath`, lock timeout) |

The registration `AddJsonFileTodoData` in `DataServiceCollectionExtensions` puts it together. Controllers still depend only on `ITodoRepository` and did not change.

## File states

The file is checked on every operation, not only at start-up.

| File state | What happens | Log |
|---|---|---|
| Exists and is valid | Tasks are loaded; sample data is **not** added, even if the file holds an empty list | `Debug`: `Loaded N tasks from …` |
| Does not exist | Start from scratch: four sample tasks if `Todo:SeedSampleData` is `true`, otherwise empty. The file is created right away, even by a read, so all instances see the same sample tasks. | `Information`: `Task file … does not exist, starting from scratch.` |
| Corrupted | The file is renamed to `todos.json.corrupt-<UTC timestamp>` and the API starts from scratch as above | `Error`: `Task file … is corrupted and was moved to …` with the reason |

A file counts as corrupted when it is not valid JSON, is not a list of tasks, contains `null` instead of a task, misses a required field (`id`, `title`, `createdAtUtc`), has `null` in `title`, has an unknown `priority`, or contains the same `id` twice.

The corrupted file is moved aside rather than overwritten, so it can be inspected or repaired by hand later.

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
`version` was added later as well. Tasks without it load with version `0`.

## Tests

Tests never touch `src/UAI.ZeroVP.API/data/`. The API test factories set `Todo:Storage:FilePath` to an empty value, and the data-layer tests use a temporary folder that is deleted after each test.

| Test class | What it covers |
|---|---|
| `JsonFileTodoStoreTests` | Save and load of all fields, missing file, corrupted file variants, backup of the corrupted file, atomic overwrite |
| `JsonFileTodoRepositoryTests` | Two repositories over one file (= two instances): changes are visible through the other one, concurrent writes lose no task, an update from a stale version in the other instance is rejected, sample data are created once, a failed write leaves the file unchanged, waiting for and timing out on the lock, the snapshot sees manual edits and writes of the other instance, a file without `version` |
| `JsonFileTodoDataTests` | DI registration; a change is in the file immediately; a host is stopped and a new host on the same file loads the tasks (restart), changes and deletions survive, a corrupted file at start |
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

## Snapshot

Reading the file is the expensive part of an operation on Windows: the antivirus scans a freshly written
file when it is opened, which takes 5–10 ms. Under load all requests of an instance queue for the lock,
so the delay adds up (see [api-performance.md](api-performance.md#json-file-storage-under-load)).

Each repository therefore keeps the tasks from its last read or write together with the file's last-write
time and size. Under the lock it compares them with the current file and reads the file only when they differ,
that is after a write of another instance or a manual edit. When a write would leave the same last-write time
as before (two writes within one clock tick of the file system), the time is moved forward by one millisecond,
so another instance cannot mistake the new file for the old one.

This relies on a file system with at least millisecond timestamps (NTFS, ext4, Docker volumes), not FAT.

## Limitations

- Every write rewrites the whole file and all writes of all instances are serialized by one lock.
  The file suits a teaching API with hundreds of tasks, not a large data set; a database would replace it.
- `GET /api/todos` supports paging (`skip`, `take`), but the repository still loads all tasks;
  paging limits the response, not the work of the storage.

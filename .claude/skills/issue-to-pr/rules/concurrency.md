# Optimistic concurrency rules

## Current public contract

- `TodoItem` and `TodoItemDto` carry `int Version` (`version` in JSON).
- New tasks and legacy records without `version` start at `0`.
- `PUT` accepts an optional version. A supplied stale version returns `409 Conflict`
  ProblemDetails; an omitted version uses the version read by the endpoint.
- The repository always compares and increments versions atomically on updates,
  including updates from clients that omit the optional HTTP version.
- `DELETE` remains unconditional and does not accept a version.
- `POST /complete` uses the repository version check when changing an incomplete task.
  If the endpoint reads an already completed task, it returns that DTO without saving:
  version, audit time, and completion time stay unchanged. Normal PUT still saves.

## Implementation

`InMemoryTodoRepository` checks and increments under its lock. A stale update throws
`TodoConcurrencyException`; the API translates it to `409`. A missing task returns
null and maps to `404`. Keep this translation in API.

`InMemoryTodoRepository` holds the file lock (`JsonFileTodoRepository.LockFileAsync`) over the entire reload-modify-save operation.
Never split repository comparison and saving across lock scopes. Controllers and
read-only MCP tools depend on `ITodoRepository`; preserve singleton registration.

## Tests

Cover matching and stale updates, two updates based on the same original version,
optional HTTP versions, unconditional deletion, legacy version zero, and repeated
completion through both in-memory and persistent HTTP paths. Exercise separate
processes for shared additions, stale updates, and lock release after process exit.

# Architecture rules

UAI.ZeroVP is a .NET 10 ToDo REST API in three projects. Dependencies point one way only:

```text
UAI.ZeroVP.DTO  ◄──  UAI.ZeroVP.API  ──►  UAI.ZeroVP.Data
```

## Scope of a change

- Make the **smallest change that meets the acceptance criteria**. Do not refactor, rename or "improve" code that the issue does not need.
- Prefer reusing an existing method over adding a new one. For example, compute a count from `GetAllAsync` unless the issue asks for a dedicated repository operation.
- When the issue is ambiguous, choose the option that changes the fewest public contracts, and state the choice in the plan.

## Where code belongs

| Project | Put here | Never put here |
|---|---|---|
| **DTO** `src/UAI.ZeroVP.DTO` | Request and response contracts as `sealed record`, contract enums (`TodoPriority`), DataAnnotations validation, JSON converters for contract types | references to Data or API, entities, business logic |
| **Data** `src/UAI.ZeroVP.Data` | Entity `TodoItem` and its enums (`TodoItemPriority`), `ITodoRepository` and its implementation `InMemoryTodoRepository`, the file class `JsonFileTodoRepository`, sample data (`TodoSampleData`), options classes, DI registration (`DataServiceCollectionExtensions`) | references to DTO, ASP.NET Core types, HTTP status codes, DTO mapping |
| **API** `src/UAI.ZeroVP.API` | Controllers, mapping entity ↔ DTO (`Mapping/TodoMapper.cs`), ProblemDetails responses, MCP tools (`Mcp/`), OpenAPI transformers, configuration in `Program.cs` and the `Startup/` extension methods (`TodoServiceExtensions` for services, `TodoPipelineExtensions` for middleware and endpoints) | storage logic, direct file access |

- Data never references DTO. When the entity needs a value the contract also has, such as the priority, Data gets its own type and `TodoMapper` converts between the two with an explicit `switch`, never a cast.
- Controllers and MCP tools depend on `ITodoRepository` only, never on a concrete repository.
- Mapping is done with extension methods in `TodoMapper` (`ToDto`, `ToEntity`, `ApplyTo`). Do not map inside controllers.
- Internal entity fields (for example `UpdatedAtUtc`) never appear in a DTO.

## Repository changes

`ITodoRepository` has **one** implementation, `InMemory/InMemoryTodoRepository.cs`. Two classes, one job each:

1. `InMemory/InMemoryTodoRepository.cs` keeps the tasks in a dictionary and contains all the logic (filtering, sorting, all-or-nothing batches, version checks). Its constructor loads the file, every operation does `using (await LockAsync(...))` → `ReloadFromFile()` → work in memory → `SaveToFile()` if something changed, and `Dispose()` saves one last time when the app stops.
2. `JsonFile/JsonFileTodoRepository.cs` only works with the file: `GetStoredItems()`, `Save(items)`, `LockFile()` / `LockFileAsync()`. It keeps no tasks and does not implement `ITodoRepository`.

Without a file path, `InMemoryTodoRepository` is created without a `JsonFileTodoRepository` and its file steps do nothing.

Repositories never add sample data themselves. They get initial items: `AddInMemoryTodoData` and `AddJsonFileTodoData` pass `TodoSampleData.Create(now)` when `Todo:SeedSampleData` is `true`; with a file, they are used only when the file does not exist yet or is broken.

When you add or change a repository method:

- add it to the interface and implement it in `InMemoryTodoRepository` in the same shape as the existing methods;
- keep every read-modify-write step inside **one** `LockAsync` block that starts with `ReloadFromFile()` and ends with `SaveToFile()` for a change, so that several API instances sharing the file stay consistent (see `docs/persistence.md` and `docs/multiple-instances.md`);
- give new parameters default values and put them after the existing ones, so existing callers still compile;
- update every caller in the **same commit** (see `repository.md`).

## API conventions

- Task endpoints live in `TodosController` under `api/todos`, and diagnostics live in `InfoController` under `api/info`. Use route constraints such as `{id:guid}`.
- Every action has XML docs with `<summary>`, `<param>` and one `<response code="...">` per status code, plus a matching `[ProducesResponseType]`.
- Errors use ProblemDetails:
  - 404 via the existing `NotFoundTodo(id)` helper;
  - other errors via `Problem(statusCode:, title:, detail:)`;
  - validation errors come automatically from `[ApiController]` as `ValidationProblemDetails`.
- Get the current time from the injected `TimeProvider`, never from `DateTime.Now` or `DateTimeOffset.UtcNow`.
- Pass client strings through `ForLog(...)` before you log them (log-forging protection).
- `201 Created` responses use `CreatedAtRoute(nameof(GetById), ...)`.
- JSON settings are configured once in `Program.cs` (`ConfigureJson`): enums as strings, strict numbers. Do not add per-endpoint serializer settings.

## Configuration

- New settings go in a configuration section, read with a default value in the matching `Startup/` extension method: service settings in `TodoServiceExtensions` (`builder.Configuration.GetValue("Section:Key", default)`), middleware and endpoint settings in `TodoPipelineExtensions` (`app.Configuration.GetValue("Section:Key", default)`).
- Every new setting must also work as an environment variable with a double underscore (`Section__Key`), which is how Docker passes it.
- Document every new setting in `README.md` or the relevant file in `docs/`.

## MCP tools

- MCP tools in `src/UAI.ZeroVP.API/Mcp/TodoTools.cs` are read-only (`ReadOnly = true, Destructive = false`) unless the issue explicitly asks for writes.
- They return the same DTO shape as the REST API, serialized with the same JSON options.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.JsonFile;

namespace UAI.ZeroVP.Data.InMemory;

/// <summary>
/// The task repository the API works with. The tasks are kept in memory, in a dictionary.
/// <para>
/// With a <see cref="JsonFileTodoRepository"/>, the tasks are also kept in a JSON file
/// that all running instances of the API share:
/// </para>
/// <list type="number">
/// <item><b>Start</b> – the constructor loads the tasks from the file. The API creates the repository
/// right after it starts (see <c>Program.cs</c>), so this happens when the app starts.</item>
/// <item><b>Every operation</b> – locks the file, loads it again (another instance may have
/// changed it in the meantime), works with the tasks in memory and, if something changed,
/// saves them right away. A crash therefore loses nothing that was already saved.</item>
/// <item><b>Shutdown</b> – <see cref="Dispose"/> saves the tasks one last time.</item>
/// </list>
/// <para>
/// Without a JSON repository the tasks live only in memory and disappear when the app stops.
/// Tests use this, and so does the API when no file path is configured.
/// </para>
/// </summary>
public sealed class InMemoryTodoRepository : ITodoRepository, IDisposable
{
    // The tasks, by their ID.
    private readonly Dictionary<Guid, TodoItem> _items = new();

    // Lets only one operation of this instance use the tasks at a time; the file lock
    // does the same between instances. Requests wait for it without blocking a thread.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Where the tasks are saved, or null when they live only in memory.
    private readonly JsonFileTodoRepository? _json;

    // Writes one line when the tasks are loaded at start and one when they are saved at shutdown.
    private readonly ILogger<InMemoryTodoRepository> _logger = NullLogger<InMemoryTodoRepository>.Instance;

    /// <summary>Creates an empty repository that keeps the tasks only in memory.</summary>
    public InMemoryTodoRepository()
        : this([])
    {
    }

    /// <summary>Creates a repository that keeps the tasks only in memory and starts with the given ones.</summary>
    /// <param name="initialItems">The tasks to start with; may be empty.</param>
    public InMemoryTodoRepository(IEnumerable<TodoItem> initialItems)
    {
        ArgumentNullException.ThrowIfNull(initialItems);

        ReplaceAll(initialItems);
    }

    /// <summary>
    /// Creates a repository that keeps the tasks in memory and in the JSON file, and loads them from the file.
    /// </summary>
    /// <param name="json">The JSON file the tasks are loaded from and saved to.</param>
    /// <param name="initialItems">
    /// The tasks to start with when the file does not exist yet (the first start) or is broken,
    /// for example the sample data. They are saved right away, so every instance starts with the same tasks.
    /// </param>
    /// <param name="logger">Logs the start and the shutdown; optional.</param>
    public InMemoryTodoRepository(
        JsonFileTodoRepository json,
        IEnumerable<TodoItem> initialItems,
        ILogger<InMemoryTodoRepository>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(initialItems);

        _json = json;
        _logger = logger ?? NullLogger<InMemoryTodoRepository>.Instance;

        using (json.LockFile())
        {
            var storedItems = json.GetStoredItems();
            if (storedItems is not null)
            {
                ReplaceAll(storedItems);
            }
            else
            {
                ReplaceAll(initialItems);
                json.Save(_items.Values);
            }
        }

        _logger.LogInformation("Started with {Count} tasks from {FilePath}.", _items.Count, json.FilePath);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            return _items.Values
                .Where(item => userId is null || string.Equals(item.UserId, userId, StringComparison.Ordinal))
                .Where(item => isCompleted is null || item.IsCompleted == isCompleted)
                .OrderByDescending(item => item.Priority)
                .ThenBy(item => item.CreatedAtUtc)
                .Select(item => item.Clone())
                .ToList();
        }
    }

    /// <inheritdoc />
    public async Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            return _items.TryGetValue(id, out var item) ? item.Clone() : null;
        }
    }

    /// <inheritdoc />
    public async Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            if (_items.ContainsKey(item.Id))
            {
                throw new InvalidOperationException($"Úkol s identifikátorem {item.Id} již existuje.");
            }

            _items.Add(item.Id, item.Clone());

            SaveToFile();
            return item.Clone();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();

        // Check the whole batch first and add only then: either all tasks are added, or none.
        var batch = items
            .Select(item => item?.Clone() ?? throw new ArgumentException("Dávka nesmí obsahovat null.", nameof(items)))
            .ToList();

        if (batch.DistinctBy(item => item.Id).Count() != batch.Count)
        {
            throw new InvalidOperationException("Dávka obsahuje více úkolů se stejným identifikátorem.");
        }

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            var existing = batch.FirstOrDefault(item => _items.ContainsKey(item.Id));
            if (existing is not null)
            {
                throw new InvalidOperationException($"Úkol s identifikátorem {existing.Id} již existuje.");
            }

            foreach (var item in batch)
            {
                _items.Add(item.Id, item);
            }

            SaveToFile();
            return batch.Select(item => item.Clone()).ToList();
        }
    }

    /// <inheritdoc />
    public async Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            if (!_items.TryGetValue(item.Id, out var stored))
            {
                return null;
            }

            // Optimistic concurrency: the change must start from the version that is stored now.
            // Otherwise it would silently overwrite a change someone else saved in the meantime.
            if (stored.Version != item.Version)
            {
                throw new TodoConcurrencyException(item.Id, item.Version, stored.Version);
            }

            var updated = item with { Version = stored.Version + 1 };
            _items[item.Id] = updated;

            SaveToFile();
            return updated.Clone();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            if (!_items.TryGetValue(id, out var stored))
            {
                return false;
            }

            // Optimistic concurrency: delete only a task that has not changed since the caller read it.
            if (expectedVersion is { } version && stored.Version != version)
            {
                throw new TodoConcurrencyException(id, version, stored.Version);
            }

            _items.Remove(id);

            SaveToFile();
            return true;
        }
    }

    /// <inheritdoc />
    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using (await LockAsync(cancellationToken))
        {
            ReloadFromFile();

            return _items.Count;
        }
    }

    /// <summary>
    /// Graceful shutdown: saves the tasks to the file one last time. The DI container calls this
    /// when the app stops (Ctrl+C, <c>docker stop</c>).
    /// <para>
    /// Every change is already saved when it happens, so normally the file does not change here.
    /// The file is loaded first all the same: another instance may have saved changes since this
    /// instance last read it, and saving without loading would delete them.
    /// </para>
    /// </summary>
    public void Dispose()
    {
        if (_json is null)
        {
            return;
        }

        _gate.Wait();
        try
        {
            using (_json.LockFile())
            {
                ReloadFromFile();
                SaveToFile();
            }

            _logger.LogInformation("Saved {Count} tasks to {FilePath} on shutdown.", _items.Count, _json.FilePath);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Waits until this operation may use the tasks: first for the other operations of this
    /// instance, then for the other instances (the file lock). Disposing the result lets the next one in.
    /// </summary>
    private async Task<IDisposable> LockAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var fileLock = _json is null ? null : await _json.LockFileAsync(cancellationToken);
            return new Unlocker(_gate, fileLock);
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    /// <summary>
    /// Replaces the tasks in memory with the ones in the file, so this instance sees what the others saved.
    /// When the file is missing or broken, the tasks in memory stay and the next save writes them back.
    /// </summary>
    private void ReloadFromFile()
    {
        var storedItems = _json?.GetStoredItems();
        if (storedItems is not null)
        {
            ReplaceAll(storedItems);
        }
    }

    /// <summary>Saves all tasks in memory to the file. Does nothing when the tasks live only in memory.</summary>
    private void SaveToFile() => _json?.Save(_items.Values);

    /// <summary>Replaces the tasks in memory with copies of <paramref name="items"/>.</summary>
    private void ReplaceAll(IEnumerable<TodoItem> items)
    {
        _items.Clear();
        foreach (var item in items)
        {
            _items[item.Id] = item.Clone();
        }
    }

    /// <summary>Releases the file lock and then the lock of this instance.</summary>
    private sealed class Unlocker(SemaphoreSlim gate, IDisposable? fileLock) : IDisposable
    {
        public void Dispose()
        {
            fileLock?.Dispose();
            gate.Release();
        }
    }
}

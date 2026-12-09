using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;

namespace UAI.ZeroVP.Data.InMemory;

/// <summary>
/// Úložiště úkolů v operační paměti procesu.
/// <para>
/// Data žijí jen v paměti běžícího procesu: restart aplikace nebo zastavení kontejneru
/// je smaže a každá replika má vlastní, na ostatních nezávislou sadu dat.
/// </para>
/// <para>
/// Webový server obsluhuje požadavky ve více vláknech současně. Všechny operace proto
/// běží pod jedním zámkem: samotný <c>ConcurrentDictionary</c> by nestačil, protože
/// dávka (<see cref="AddRangeAsync"/>) i porovnání verze se zápisem (<see cref="UpdateAsync"/>)
/// jsou víc kroků, které musí proběhnout jako celek. Operace jsou krátké a bez čekání na I/O,
/// takže zámek propustnost znatelně nesníží. Samotné operace dělá <see cref="TodoCollection"/>.
/// </para>
/// </summary>
public sealed class InMemoryTodoRepository : ITodoRepository
{
    private readonly TodoCollection _items;
    private readonly Lock _gate = new();

    /// <summary>Vytvoří prázdné úložiště.</summary>
    public InMemoryTodoRepository()
        : this([])
    {
    }

    /// <summary>Vytvoří úložiště, které začíná danými úkoly.</summary>
    /// <param name="initialItems">
    /// Počáteční úkoly, například ukázková data z <see cref="SampleData.TodoSampleData"/>; může být prázdné.
    /// Úložiště si je zkopíruje.
    /// </param>
    public InMemoryTodoRepository(IEnumerable<TodoItem> initialItems)
    {
        _items = new TodoCollection(initialItems);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.GetAll(userId, isCompleted));
        }
    }

    /// <inheritdoc />
    public Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.GetById(id));
        }
    }

    /// <inheritdoc />
    public Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.Add(item));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();

        // Pod zámkem nikdo jiný nečte, takže dávku uvidí buď celou, nebo vůbec.
        lock (_gate)
        {
            return Task.FromResult(_items.AddRange(items));
        }
    }

    /// <inheritdoc />
    public Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.Update(item));
        }
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.Delete(id, expectedVersion));
        }
    }

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.Count);
        }
    }
}

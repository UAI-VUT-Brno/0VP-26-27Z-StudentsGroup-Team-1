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
/// takže zámek propustnost znatelně nesníží.
/// </para>
/// </summary>
public sealed class InMemoryTodoRepository : ITodoRepository
{
    private readonly Dictionary<Guid, TodoItem> _items = new();
    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Vytvoří úložiště a naplní ho buď dodanými úkoly, nebo (volitelně) ukázkovými daty.
    /// </summary>
    /// <param name="options">Nastavení úložiště.</param>
    /// <param name="timeProvider">Zdroj času – umožňuje čas podvrhnout v testech.</param>
    /// <param name="initialItems">
    /// Úkoly, kterými úložiště začíná – např. načtené ze souboru z minulého běhu.
    /// Pokud jsou zadané (i prázdný seznam), ukázková data se nevkládají.
    /// </param>
    public InMemoryTodoRepository(
        InMemoryTodoOptions? options = null,
        TimeProvider? timeProvider = null,
        IEnumerable<TodoItem>? initialItems = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (initialItems is not null)
        {
            foreach (var item in initialItems)
            {
                _items[item.Id] = item.Clone();
            }
        }
        else if (options?.SeedSampleData ?? true)
        {
            Seed();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            IReadOnlyList<TodoItem> result = _items.Values
                .Where(item => userId is null || string.Equals(item.UserId, userId, StringComparison.Ordinal))
                .Where(item => isCompleted is null || item.IsCompleted == isCompleted)
                .OrderByDescending(item => item.Priority)
                .ThenBy(item => item.CreatedAtUtc)
                .Select(item => item.Clone())
                .ToList();

            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_items.TryGetValue(id, out var item) ? item.Clone() : null);
        }
    }

    /// <inheritdoc />
    public Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        var stored = item.Clone();

        lock (_gate)
        {
            if (!_items.TryAdd(stored.Id, stored))
            {
                throw new InvalidOperationException($"Úkol s identifikátorem {stored.Id} již existuje.");
            }
        }

        return Task.FromResult(stored.Clone());
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();

        // Kopie a kontroly vstupu se udělají předem, mimo zámek.
        var batch = items
            .Select(item => item?.Clone() ?? throw new ArgumentException("Dávka nesmí obsahovat null.", nameof(items)))
            .ToList();

        if (batch.DistinctBy(item => item.Id).Count() != batch.Count)
        {
            throw new InvalidOperationException("Dávka obsahuje více úkolů se stejným identifikátorem.");
        }

        lock (_gate)
        {
            // Všechno, nebo nic: nejdřív se ověří celá dávka, teprve pak se zapisuje.
            // Pod zámkem nikdo jiný nečte, takže dávku uvidí buď celou, nebo vůbec.
            var existing = batch.FirstOrDefault(item => _items.ContainsKey(item.Id));
            if (existing is not null)
            {
                throw new InvalidOperationException($"Úkol s identifikátorem {existing.Id} již existuje.");
            }

            foreach (var stored in batch)
            {
                _items.Add(stored.Id, stored);
            }
        }

        IReadOnlyList<TodoItem> result = batch.Select(item => item.Clone()).ToList();

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        TodoItem replacement;

        lock (_gate)
        {
            if (!_items.TryGetValue(item.Id, out var existing))
            {
                return Task.FromResult<TodoItem?>(null);
            }

            // Optimistic concurrency: změna musí vycházet z právě uložené verze.
            // Jinak by tiše přepsala změnu, kterou mezitím uložil jiný požadavek.
            if (existing.Version != item.Version)
            {
                throw new TodoConcurrencyException(item.Id, item.Version, existing.Version);
            }

            // Novou verzi dostane jen uložená kopie; vstup volajícího zůstane, jak byl.
            replacement = item with { Version = existing.Version + 1 };
            _items[item.Id] = replacement;
        }

        // Stejně jako ostatní metody vrací kopii, ne instanci uloženou ve slovníku.
        return Task.FromResult<TodoItem?>(replacement.Clone());
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_items.TryGetValue(id, out var existing))
            {
                return Task.FromResult(false);
            }

            // Optimistic concurrency: smazat se smí jen úkol, který se od načtení nezměnil.
            if (expectedVersion is { } version && existing.Version != version)
            {
                throw new TodoConcurrencyException(id, version, existing.Version);
            }

            return Task.FromResult(_items.Remove(id));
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

    /// <summary>Uživatel, kterému patří ukázkové úkoly.</summary>
    public const string SampleUserId = "demo";

    /// <summary>Vloží ukázkové úkoly, aby API hned po startu nevracelo prázdný seznam.</summary>
    private void Seed()
    {
        var now = _timeProvider.GetUtcNow();

        AddSeedItem(new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = SampleUserId,
            Title = "Připravit ukázkové API",
            Description = "Tři projekty: DTO, Data, API.",
            Priority = TodoItemPriority.High,
            IsCompleted = true,
            CreatedAtUtc = now.AddDays(-2),
            // Dokončený úkol: hotovo hodinu po založení.
            CompletedAtUtc = now.AddDays(-2).AddHours(1),
            UpdatedAtUtc = now.AddDays(-2)
        });

        AddSeedItem(new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = SampleUserId,
            Title = "Napsat Dockerfile",
            Description = "Vícefázový build nad SDK a runtime image.",
            Priority = TodoItemPriority.High,
            IsCompleted = false,
            CreatedAtUtc = now.AddDays(-1),
            CompletedAtUtc = null,
            UpdatedAtUtc = now.AddDays(-1)
        });

        AddSeedItem(new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = SampleUserId,
            Title = "Vyzkoušet docker compose",
            Description = "Spustit API ve dvou replikách.",
            Priority = TodoItemPriority.Normal,
            IsCompleted = false,
            CreatedAtUtc = now.AddHours(-3),
            CompletedAtUtc = null,
            UpdatedAtUtc = now.AddHours(-3)
        });

        AddSeedItem(new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = SampleUserId,
            Title = "Uklidit nepoužité image",
            Description = "docker image prune",
            Priority = TodoItemPriority.Low,
            IsCompleted = false,
            CreatedAtUtc = now.AddMinutes(-30),
            CompletedAtUtc = null,
            UpdatedAtUtc = now.AddMinutes(-30)
        });
    }

    /// <summary>Vloží jeden ukázkový úkol. Volá se jen z konstruktoru, takže nepotřebuje zámek.</summary>
    private void AddSeedItem(TodoItem item)
    {
        _items[item.Id] = item;
    }
}

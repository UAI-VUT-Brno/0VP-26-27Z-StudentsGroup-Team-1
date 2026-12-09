using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;

namespace UAI.ZeroVP.Data.InMemory;

/// <summary>
/// Úkoly v paměti a operace nad nimi: filtr a řazení, přidání, dávka "všechno, nebo nic",
/// kontrola verze a mazání. Sama nic nezamyká a nečte ani nezapisuje soubory – to dělají
/// úložiště, která ji používají: <see cref="InMemoryTodoRepository"/> drží jednu kolekci pod zámkem,
/// <see cref="JsonFile.JsonFileTodoRepository"/> ji pro každou operaci naplní úkoly ze souboru.
/// <para>
/// Ven dává jen kopie, takže volající nemůže uložené úkoly změnit mimo její metody.
/// </para>
/// </summary>
internal sealed class TodoCollection
{
    private readonly Dictionary<Guid, TodoItem> _items = new();

    /// <summary>Vytvoří kolekci s kopiemi daných úkolů.</summary>
    /// <param name="items">Počáteční úkoly; může jít i o prázdný seznam.</param>
    public TodoCollection(IEnumerable<TodoItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        foreach (var item in items)
        {
            _items[item.Id] = item.Clone();
        }
    }

    /// <summary>Počet úkolů.</summary>
    public int Count => _items.Count;

    /// <summary>Úkoly podle filtru, seřazené od nejvyšší priority a při shodě od nejstaršího.</summary>
    public IReadOnlyList<TodoItem> GetAll(string? userId = null, bool? isCompleted = null) =>
        _items.Values
            .Where(item => userId is null || string.Equals(item.UserId, userId, StringComparison.Ordinal))
            .Where(item => isCompleted is null || item.IsCompleted == isCompleted)
            .OrderByDescending(item => item.Priority)
            .ThenBy(item => item.CreatedAtUtc)
            .Select(item => item.Clone())
            .ToList();

    /// <summary>Úkol podle identifikátoru, nebo <c>null</c>.</summary>
    public TodoItem? GetById(Guid id) => _items.TryGetValue(id, out var item) ? item.Clone() : null;

    /// <summary>Přidá úkol. Úkol se stejným identifikátorem už existovat nesmí.</summary>
    public TodoItem Add(TodoItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var stored = item.Clone();
        if (!_items.TryAdd(stored.Id, stored))
        {
            throw new InvalidOperationException($"Úkol s identifikátorem {stored.Id} již existuje.");
        }

        return stored.Clone();
    }

    /// <summary>
    /// Přidá všechny úkoly, nebo žádný: nejdřív se ověří celá dávka, teprve pak se zapisuje.
    /// </summary>
    public IReadOnlyList<TodoItem> AddRange(IEnumerable<TodoItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var batch = items
            .Select(item => item?.Clone() ?? throw new ArgumentException("Dávka nesmí obsahovat null.", nameof(items)))
            .ToList();

        if (batch.DistinctBy(item => item.Id).Count() != batch.Count)
        {
            throw new InvalidOperationException("Dávka obsahuje více úkolů se stejným identifikátorem.");
        }

        var existing = batch.FirstOrDefault(item => _items.ContainsKey(item.Id));
        if (existing is not null)
        {
            throw new InvalidOperationException($"Úkol s identifikátorem {existing.Id} již existuje.");
        }

        foreach (var stored in batch)
        {
            _items.Add(stored.Id, stored);
        }

        return batch.Select(item => item.Clone()).ToList();
    }

    /// <summary>
    /// Nahradí úkol a vrátí ho s verzí o jedna vyšší, nebo <c>null</c>, pokud neexistuje.
    /// Předaný úkol se nemění.
    /// </summary>
    /// <exception cref="TodoConcurrencyException">Uložený úkol má jinou verzi než předaný.</exception>
    public TodoItem? Update(TodoItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!_items.TryGetValue(item.Id, out var existing))
        {
            return null;
        }

        // Optimistic concurrency: změna musí vycházet z právě uložené verze.
        // Jinak by tiše přepsala změnu, kterou mezitím uložil jiný požadavek.
        if (existing.Version != item.Version)
        {
            throw new TodoConcurrencyException(item.Id, item.Version, existing.Version);
        }

        var replacement = item with { Version = existing.Version + 1 };
        _items[item.Id] = replacement;

        return replacement.Clone();
    }

    /// <summary>
    /// Smaže úkol; vrací <c>false</c>, pokud neexistuje. S <paramref name="expectedVersion"/>
    /// smaže jen úkol s touto verzí.
    /// </summary>
    /// <exception cref="TodoConcurrencyException">Úkol má jinou verzi než <paramref name="expectedVersion"/>.</exception>
    public bool Delete(Guid id, int? expectedVersion)
    {
        if (!_items.TryGetValue(id, out var existing))
        {
            return false;
        }

        // Optimistic concurrency: smazat se smí jen úkol, který se od načtení nezměnil.
        if (expectedVersion is { } version && existing.Version != version)
        {
            throw new TodoConcurrencyException(id, version, existing.Version);
        }

        return _items.Remove(id);
    }
}

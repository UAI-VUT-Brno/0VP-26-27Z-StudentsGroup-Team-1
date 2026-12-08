using UAI.ZeroVP.DTO;

namespace UAI.ZeroVP.Data.Entities;

/// <summary>
/// Entita úkolu tak, jak ji drží datová vrstva.
/// Oproti <see cref="TodoItemDto"/> obsahuje i interní pole <see cref="UpdatedAtUtc"/>,
/// které se ven z API nikdy neposílá.
/// </summary>
public sealed class TodoItem
{
    /// <summary>Jednoznačný identifikátor úkolu.</summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Identifikátor uživatele, kterému úkol patří. Nastaví se při založení a už se nemění.
    /// <c>null</c> mají jen úkoly ze souboru uloženého před zavedením uživatelů.
    /// </summary>
    public string? UserId { get; init; }

    /// <summary>Krátký název úkolu.</summary>
    public required string Title { get; set; }

    /// <summary>Volitelný podrobnější popis.</summary>
    public string? Description { get; set; }

    /// <summary>Priorita úkolu.</summary>
    public TodoPriority Priority { get; set; } = TodoPriority.Normal;

    /// <summary>Příznak, zda je úkol hotový.</summary>
    public bool IsCompleted { get; set; }

    /// <summary>Termín splnění (UTC), nebo <c>null</c> pokud úkol termín nemá.</summary>
    public DateTimeOffset? DueAtUtc { get; set; }

    /// <summary>Okamžik vytvoření (UTC).</summary>
    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Okamžik dokončení (UTC), nebo <c>null</c> pokud úkol hotový není.</summary>
    public DateTimeOffset? CompletedAtUtc { get; set; }

    /// <summary>Interní audit – poslední změna záznamu. Do DTO se nepromítá.</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>
    /// Verze záznamu pro optimistic concurrency. Nový úkol má 0, každé úspěšné
    /// <see cref="Abstractions.ITodoRepository.UpdateAsync"/> ji v úložišti zvýší o jedna
    /// a novou verzi vrátí v uloženém úkolu; úkol, který se metodě předal, si ponechá původní verzi.
    /// Úkoly ze souboru uloženého před zavedením verzí mají 0.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// Vytvoří hlubokou kopii entity. In-memory repozitář ji používá proto,
    /// aby volající nemohl omylem změnit uložený stav mimo repozitář
    /// (u databázového úložiště tuto roli plní mapování na řádky tabulky).
    /// </summary>
    public TodoItem Clone() => new()
    {
        Id = Id,
        UserId = UserId,
        Title = Title,
        Description = Description,
        Priority = Priority,
        IsCompleted = IsCompleted,
        DueAtUtc = DueAtUtc,
        CreatedAtUtc = CreatedAtUtc,
        CompletedAtUtc = CompletedAtUtc,
        UpdatedAtUtc = UpdatedAtUtc,
        Version = Version
    };

    /// <summary>
    /// Vrátí novou instanci, která je dokončená. Pravidlo "hotový úkol má čas dokončení" tak
    /// platí přímo v entitě. Už dokončený úkol si ponechá původní <see cref="CompletedAtUtc"/>,
    /// aby opakované dokončení nepřepsalo, kdy byl úkol skutečně hotový. Původní instance se nemění.
    /// </summary>
    /// <param name="nowUtc">Aktuální čas (UTC); uloží se do <see cref="UpdatedAtUtc"/>.</param>
    public TodoItem Complete(DateTimeOffset nowUtc)
    {
        var completed = Clone();
        if (!IsCompleted)
        {
            completed.CompletedAtUtc = nowUtc;
        }

        completed.IsCompleted = true;
        completed.UpdatedAtUtc = nowUtc;
        return completed;
    }

    /// <summary>
    /// Vrátí novou instanci, která není dokončená a nemá čas dokončení – nedokončený úkol
    /// nesmí nést čas, kdy byl hotový. Původní instance se nemění.
    /// </summary>
    /// <param name="nowUtc">Aktuální čas (UTC); uloží se do <see cref="UpdatedAtUtc"/>.</param>
    public TodoItem Reopen(DateTimeOffset nowUtc)
    {
        var reopened = Clone();
        reopened.IsCompleted = false;
        reopened.CompletedAtUtc = null;
        reopened.UpdatedAtUtc = nowUtc;
        return reopened;
    }

    /// <summary>
    /// Vrátí novou instanci s upravenými poli, která smí měnit uživatel. Stav dokončení,
    /// identita, uživatel a verze zůstávají. Původní instance se nemění.
    /// </summary>
    /// <param name="title">Nový název.</param>
    /// <param name="description">Nový popis, nebo <c>null</c> pro úkol bez popisu.</param>
    /// <param name="priority">Nová priorita.</param>
    /// <param name="dueAtUtc">Nový termín (UTC), nebo <c>null</c> pro úkol bez termínu.</param>
    /// <param name="nowUtc">Aktuální čas (UTC); uloží se do <see cref="UpdatedAtUtc"/>.</param>
    public TodoItem Edit(string title, string? description, TodoPriority priority, DateTimeOffset? dueAtUtc, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(title);

        var edited = Clone();
        edited.Title = title;
        edited.Description = description;
        edited.Priority = priority;
        edited.DueAtUtc = dueAtUtc;
        edited.UpdatedAtUtc = nowUtc;
        return edited;
    }
}

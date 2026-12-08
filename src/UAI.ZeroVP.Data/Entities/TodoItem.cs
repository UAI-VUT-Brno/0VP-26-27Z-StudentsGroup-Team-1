using UAI.ZeroVP.DTO;

namespace UAI.ZeroVP.Data.Entities;

/// <summary>
/// Entita úkolu tak, jak ji drží datová vrstva.
/// Oproti <see cref="TodoItemDto"/> obsahuje i interní pole <see cref="UpdatedAtUtc"/>,
/// které se ven z API nikdy neposílá.
/// <para>
/// Instance se po vytvoření nemění, aby žádný kód nemohl úkol změnit jen napůl – třeba ho označit
/// jako hotový a zapomenout čas dokončení. Změněný úkol vzniká jako nová instance přes
/// <see cref="Complete"/>, <see cref="Reopen"/> a <see cref="Edit"/>, které drží pravidla úkolu
/// pohromadě. Jako record se porovnává podle hodnot: dvě instance se stejnými hodnotami jsou si rovné.
/// </para>
/// </summary>
public sealed record TodoItem
{
    /// <summary>Jednoznačný identifikátor úkolu.</summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Identifikátor uživatele, kterému úkol patří. Nastaví se při založení a už se nemění.
    /// <c>null</c> mají jen úkoly ze souboru uloženého před zavedením uživatelů.
    /// </summary>
    public string? UserId { get; init; }

    /// <summary>Krátký název úkolu.</summary>
    public required string Title { get; init; }

    /// <summary>Volitelný podrobnější popis.</summary>
    public string? Description { get; init; }

    /// <summary>Priorita úkolu.</summary>
    public TodoPriority Priority { get; init; } = TodoPriority.Normal;

    /// <summary>Příznak, zda je úkol hotový.</summary>
    public bool IsCompleted { get; init; }

    /// <summary>Termín splnění (UTC), nebo <c>null</c> pokud úkol termín nemá.</summary>
    public DateTimeOffset? DueAtUtc { get; init; }

    /// <summary>Okamžik vytvoření (UTC).</summary>
    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Okamžik dokončení (UTC), nebo <c>null</c> pokud úkol hotový není.</summary>
    public DateTimeOffset? CompletedAtUtc { get; init; }

    /// <summary>Interní audit – poslední změna záznamu. Do DTO se nepromítá.</summary>
    public DateTimeOffset UpdatedAtUtc { get; init; }

    /// <summary>
    /// Verze záznamu pro optimistic concurrency. Nový úkol má 0, každé úspěšné
    /// <see cref="Abstractions.ITodoRepository.UpdateAsync"/> ji v úložišti zvýší o jedna
    /// a novou verzi vrátí v uloženém úkolu; úkol, který se metodě předal, si ponechá původní verzi.
    /// Úkoly ze souboru uloženého před zavedením verzí mají 0.
    /// </summary>
    public int Version { get; init; }

    /// <summary>
    /// Vrátí novou instanci, která je dokončená. Pravidlo "hotový úkol má čas dokončení" tak
    /// platí přímo v entitě. Už dokončený úkol si ponechá původní <see cref="CompletedAtUtc"/>,
    /// aby opakované dokončení nepřepsalo, kdy byl úkol skutečně hotový. Původní instance se nemění.
    /// </summary>
    /// <param name="nowUtc">Aktuální čas (UTC); uloží se do <see cref="UpdatedAtUtc"/>.</param>
    public TodoItem Complete(DateTimeOffset nowUtc)
    {
        var completedAtUtc = IsCompleted ? CompletedAtUtc : nowUtc;

        return this with
        {
            IsCompleted = true,
            CompletedAtUtc = completedAtUtc,
            UpdatedAtUtc = nowUtc
        };
    }

    /// <summary>
    /// Vrátí novou instanci, která není dokončená a nemá čas dokončení – nedokončený úkol
    /// nesmí nést čas, kdy byl hotový. Původní instance se nemění.
    /// </summary>
    /// <param name="nowUtc">Aktuální čas (UTC); uloží se do <see cref="UpdatedAtUtc"/>.</param>
    public TodoItem Reopen(DateTimeOffset nowUtc) => this with
    {
        IsCompleted = false,
        CompletedAtUtc = null,
        UpdatedAtUtc = nowUtc
    };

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

        return this with
        {
            Title = title,
            Description = description,
            Priority = priority,
            DueAtUtc = dueAtUtc,
            UpdatedAtUtc = nowUtc
        };
    }
}

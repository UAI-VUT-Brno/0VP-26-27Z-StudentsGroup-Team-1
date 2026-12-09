using UAI.ZeroVP.Data.Entities;

namespace UAI.ZeroVP.Data.SampleData;

/// <summary>
/// Ukázkové úkoly, aby API hned po startu nevracelo prázdný seznam. Úložiště je samo nevkládá;
/// dostanou je jako počáteční úkoly, když je zapnuté <c>Todo:SeedSampleData</c>.
/// </summary>
public static class TodoSampleData
{
    /// <summary>Uživatel, kterému patří ukázkové úkoly.</summary>
    public const string UserId = "demo";

    /// <summary>Vytvoří čtyři ukázkové úkoly s časy vztaženými k <paramref name="nowUtc"/>.</summary>
    /// <param name="nowUtc">Aktuální čas (UTC); ukázkové úkoly vznikly krátce před ním.</param>
    public static IReadOnlyList<TodoItem> Create(DateTimeOffset nowUtc) =>
    [
        new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = UserId,
            Title = "Připravit ukázkové API",
            Description = "Tři projekty: DTO, Data, API.",
            Priority = TodoItemPriority.High,
            IsCompleted = true,
            CreatedAtUtc = nowUtc.AddDays(-2),
            // Dokončený úkol: hotovo hodinu po založení.
            CompletedAtUtc = nowUtc.AddDays(-2).AddHours(1),
            UpdatedAtUtc = nowUtc.AddDays(-2)
        },
        new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = UserId,
            Title = "Napsat Dockerfile",
            Description = "Vícefázový build nad SDK a runtime image.",
            Priority = TodoItemPriority.High,
            IsCompleted = false,
            CreatedAtUtc = nowUtc.AddDays(-1),
            CompletedAtUtc = null,
            UpdatedAtUtc = nowUtc.AddDays(-1)
        },
        new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = UserId,
            Title = "Vyzkoušet docker compose",
            Description = "Spustit API ve dvou replikách.",
            Priority = TodoItemPriority.Normal,
            IsCompleted = false,
            CreatedAtUtc = nowUtc.AddHours(-3),
            CompletedAtUtc = null,
            UpdatedAtUtc = nowUtc.AddHours(-3)
        },
        new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = UserId,
            Title = "Uklidit nepoužité image",
            Description = "docker image prune",
            Priority = TodoItemPriority.Low,
            IsCompleted = false,
            CreatedAtUtc = nowUtc.AddMinutes(-30),
            CompletedAtUtc = null,
            UpdatedAtUtc = nowUtc.AddMinutes(-30)
        }
    ];
}

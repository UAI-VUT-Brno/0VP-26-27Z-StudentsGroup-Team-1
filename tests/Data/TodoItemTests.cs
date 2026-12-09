using UAI.ZeroVP.Data.Entities;

namespace UAI.ZeroVP.Tests.Data;

/// <summary>
/// Klonování entity. Na <see cref="TodoItemExtensions.Clone"/> stojí in-memory repozitář:
/// ukládá i vrací jen kopie, aby volající nemohl měnit uložený stav mimo něj.
/// </summary>
public sealed class TodoItemTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>Entita, jejíž každá vlastnost má jinou než výchozí hodnotu.</summary>
    private static TodoItem CreateFullyPopulatedItem() => new()
    {
        Id = Guid.NewGuid(),
        UserId = "jan.novak",
        Title = "Napsat Dockerfile",
        Description = "Vícefázový build.",
        Priority = TodoItemPriority.High,
        IsCompleted = true,
        DueAtUtc = CreatedAt.AddDays(7),
        CreatedAtUtc = CreatedAt,
        CompletedAtUtc = CreatedAt.AddHours(2),
        UpdatedAtUtc = CreatedAt.AddHours(3),
        Version = 7
    };

    [Fact]
    public void Clone_CopiesAllProperties()
    {
        var original = CreateFullyPopulatedItem();

        var clone = original.Clone();

        Assert.Equal(original.Id, clone.Id);
        Assert.Equal(original.UserId, clone.UserId);
        Assert.Equal(original.Title, clone.Title);
        Assert.Equal(original.Description, clone.Description);
        Assert.Equal(original.Priority, clone.Priority);
        Assert.Equal(original.IsCompleted, clone.IsCompleted);
        Assert.Equal(original.DueAtUtc, clone.DueAtUtc);
        Assert.Equal(original.CreatedAtUtc, clone.CreatedAtUtc);
        Assert.Equal(original.CompletedAtUtc, clone.CompletedAtUtc);
        Assert.Equal(original.UpdatedAtUtc, clone.UpdatedAtUtc);
    }

    [Fact]
    public void Clone_CopiesEveryPublicProperty()
    {
        // Pojistka pro budoucí změny: přibude-li do entity nová vlastnost,
        // test selže, dokud ji nedoplníme do CreateFullyPopulatedItem. Clone ji přes with { } zkopíruje sám.
        var original = CreateFullyPopulatedItem();

        var clone = original.Clone();

        foreach (var property in typeof(TodoItem).GetProperties())
        {
            var originalValue = property.GetValue(original);
            var defaultValue = property.PropertyType.IsValueType
                ? Activator.CreateInstance(property.PropertyType)
                : null;

            Assert.NotEqual(defaultValue, originalValue);
            Assert.Equal(originalValue, property.GetValue(clone));
        }
    }

    [Fact]
    public void Clone_ReturnsNewInstance()
    {
        var original = CreateFullyPopulatedItem();

        var clone = original.Clone();

        Assert.NotSame(original, clone);
    }

    [Fact]
    public void Clone_ModifyingClone_DoesNotChangeOriginal()
    {
        var original = CreateFullyPopulatedItem();
        var clone = original.Clone();

        var changed = clone with
        {
            Title = "Změněný název",
            Description = null,
            Priority = TodoItemPriority.Low,
            IsCompleted = false,
            DueAtUtc = null,
            CompletedAtUtc = null,
            UpdatedAtUtc = CreatedAt.AddDays(1)
        };

        Assert.Equal("Napsat Dockerfile", original.Title);
        Assert.Equal("Vícefázový build.", original.Description);
        Assert.Equal(TodoItemPriority.High, original.Priority);
        Assert.True(original.IsCompleted);
        Assert.Equal(CreatedAt.AddDays(7), original.DueAtUtc);
        Assert.Equal(CreatedAt.AddHours(2), original.CompletedAtUtc);
        Assert.Equal(CreatedAt.AddHours(3), original.UpdatedAtUtc);
    }

    [Fact]
    public void Clone_NullOptionalFields_StayNull()
    {
        var original = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Nedokončený úkol",
            CreatedAtUtc = CreatedAt
        };

        var clone = original.Clone();

        Assert.Null(clone.Description);
        Assert.Null(clone.DueAtUtc);
        Assert.Null(clone.CompletedAtUtc);
    }

    private static readonly DateTimeOffset Now = CreatedAt.AddDays(1);

    /// <summary>Nedokončený úkol, jehož každá vlastnost má jinou než výchozí hodnotu.</summary>
    private static TodoItem CreateOpenItem() => new()
    {
        Id = Guid.NewGuid(),
        UserId = "jan.novak",
        Title = "Napsat Dockerfile",
        Description = "Vícefázový build.",
        Priority = TodoItemPriority.High,
        IsCompleted = false,
        DueAtUtc = CreatedAt.AddDays(7),
        CreatedAtUtc = CreatedAt,
        CompletedAtUtc = null,
        UpdatedAtUtc = CreatedAt.AddHours(3),
        Version = 7
    };

    [Fact]
    public void Complete_OpenItem_SetsCompletionTimeToNow()
    {
        var completed = CreateOpenItem().Complete(Now);

        Assert.True(completed.IsCompleted);
        Assert.Equal(Now, completed.CompletedAtUtc);
        Assert.Equal(Now, completed.UpdatedAtUtc);
    }

    [Fact]
    public void Complete_AlreadyCompletedItem_KeepsOriginalCompletionTime()
    {
        var original = CreateFullyPopulatedItem();

        var completed = original.Complete(Now);

        Assert.True(completed.IsCompleted);
        Assert.Equal(CreatedAt.AddHours(2), completed.CompletedAtUtc);
        Assert.Equal(Now, completed.UpdatedAtUtc);
    }

    [Fact]
    public void Complete_OpenItem_ReturnsNewInstanceAndLeavesOriginalUnchanged()
    {
        var original = CreateOpenItem();

        var completed = original.Complete(Now);

        Assert.NotSame(original, completed);
        Assert.False(original.IsCompleted);
        Assert.Null(original.CompletedAtUtc);
        Assert.Equal(CreatedAt.AddHours(3), original.UpdatedAtUtc);
    }

    [Fact]
    public void Reopen_CompletedItem_ClearsCompletionTime()
    {
        var reopened = CreateFullyPopulatedItem().Reopen(Now);

        Assert.False(reopened.IsCompleted);
        Assert.Null(reopened.CompletedAtUtc);
        Assert.Equal(Now, reopened.UpdatedAtUtc);
    }

    [Fact]
    public void Reopen_CompletedItem_ReturnsNewInstanceAndLeavesOriginalUnchanged()
    {
        var original = CreateFullyPopulatedItem();

        var reopened = original.Reopen(Now);

        Assert.NotSame(original, reopened);
        Assert.True(original.IsCompleted);
        Assert.Equal(CreatedAt.AddHours(2), original.CompletedAtUtc);
        Assert.Equal(CreatedAt.AddHours(3), original.UpdatedAtUtc);
    }

    [Fact]
    public void Edit_NewValues_SetsEditableFieldsAndUpdatedTime()
    {
        var edited = CreateFullyPopulatedItem().Edit("Nový název", null, TodoItemPriority.Low, null, Now);

        Assert.Equal("Nový název", edited.Title);
        Assert.Null(edited.Description);
        Assert.Equal(TodoItemPriority.Low, edited.Priority);
        Assert.Null(edited.DueAtUtc);
        Assert.Equal(Now, edited.UpdatedAtUtc);
    }

    [Fact]
    public void Edit_NewValues_KeepsIdentityCompletionAndVersion()
    {
        var original = CreateFullyPopulatedItem();

        var edited = original.Edit("Nový název", null, TodoItemPriority.Low, null, Now);

        Assert.Equal(original.Id, edited.Id);
        Assert.Equal(original.UserId, edited.UserId);
        Assert.Equal(original.CreatedAtUtc, edited.CreatedAtUtc);
        Assert.Equal(original.IsCompleted, edited.IsCompleted);
        Assert.Equal(original.CompletedAtUtc, edited.CompletedAtUtc);
        Assert.Equal(original.Version, edited.Version);
    }

    [Fact]
    public void Edit_NewValues_ReturnsNewInstanceAndLeavesOriginalUnchanged()
    {
        var original = CreateFullyPopulatedItem();

        var edited = original.Edit("Nový název", null, TodoItemPriority.Low, null, Now);

        Assert.NotSame(original, edited);
        Assert.Equal("Napsat Dockerfile", original.Title);
        Assert.Equal("Vícefázový build.", original.Description);
        Assert.Equal(TodoItemPriority.High, original.Priority);
        Assert.Equal(CreatedAt.AddDays(7), original.DueAtUtc);
        Assert.Equal(CreatedAt.AddHours(3), original.UpdatedAtUtc);
    }
}

using UAI.ZeroVP.API.Mapping;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.DTO;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// Převody mezi entitou a DTO. Kromě kopírování hodnot mapper normalizuje vstup
/// (ořezání mezer, prázdný popis → <c>null</c>) a hlídá čas dokončení úkolu.
/// </summary>
public sealed class TodoMapperTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 9, 2, 10, 0, 0, TimeSpan.Zero);

    private static TodoItem CreateEntity(bool isCompleted = false) => new()
    {
        Id = Guid.NewGuid(),
        UserId = "jan.novak",
        Title = "Napsat Dockerfile",
        Description = "Vícefázový build.",
        Priority = TodoItemPriority.High,
        IsCompleted = isCompleted,
        DueAtUtc = CreatedAt.AddDays(7),
        CreatedAtUtc = CreatedAt,
        CompletedAtUtc = isCompleted ? CreatedAt.AddHours(1) : null,
        UpdatedAtUtc = CreatedAt.AddHours(1)
    };

    /// <summary>
    /// Hodnota pro porovnání vlastnosti entity s vlastností DTO. Priorita má v každé vrstvě
    /// vlastní výčet, stejné hodnoty se proto porovnávají podle názvu.
    /// </summary>
    private static object? ComparableValue(object? value) => value is Enum enumValue ? enumValue.ToString() : value;

    #region ToDto

    [Fact]
    public void ToDto_CopiesAllFields()
    {
        var entity = CreateEntity(isCompleted: true);

        var dto = entity.ToDto();

        Assert.Equal(entity.Id, dto.Id);
        Assert.Equal(entity.Title, dto.Title);
        Assert.Equal(entity.Description, dto.Description);
        Assert.Equal(TodoPriority.High, dto.Priority);
        Assert.Equal(entity.IsCompleted, dto.IsCompleted);
        Assert.Equal(entity.DueAtUtc, dto.DueAtUtc);
        Assert.Equal(entity.CreatedAtUtc, dto.CreatedAtUtc);
        Assert.Equal(entity.CompletedAtUtc, dto.CompletedAtUtc);
    }

    [Fact]
    public void ToDto_MapsEveryDtoPropertyFromSameNamedEntityProperty()
    {
        // Pojistka pro budoucí změny: přibude-li do DTO vlastnost, kterou mapper
        // nevyplní, zůstane ve výstupu API výchozí hodnota a tento test selže.
        var entity = CreateEntity(isCompleted: true);

        var dto = entity.ToDto();

        foreach (var dtoProperty in typeof(TodoItemDto).GetProperties())
        {
            var entityProperty = typeof(TodoItem).GetProperty(dtoProperty.Name);
            Assert.NotNull(entityProperty);
            Assert.Equal(ComparableValue(entityProperty.GetValue(entity)), ComparableValue(dtoProperty.GetValue(dto)));
        }
    }

    [Fact]
    public void ToDto_DoesNotExposeInternalAuditField()
    {
        // UpdatedAtUtc je interní – hlavní důvod, proč DTO existuje jako samostatná třída.
        Assert.Null(typeof(TodoItemDto).GetProperty(nameof(TodoItem.UpdatedAtUtc)));
    }

    #endregion

    #region ToEntity

    [Fact]
    public void ToEntity_CreatesNewUncompletedItemStampedWithGivenTime()
    {
        var request = new CreateTodoItemRequest { UserId = "jan.novak", Title = "Úkol", Priority = TodoPriority.Low };

        var entity = request.ToEntity(Now);

        Assert.NotEqual(Guid.Empty, entity.Id);
        Assert.Equal(TodoItemPriority.Low, entity.Priority);
        Assert.False(entity.IsCompleted);
        Assert.Null(entity.CompletedAtUtc);
        Assert.Equal(Now, entity.CreatedAtUtc);
        Assert.Equal(Now, entity.UpdatedAtUtc);
    }

    [Fact]
    public void ToEntity_CreatesItemWithoutDueDate()
    {
        // Běžné založení úkolu termín nezná – zůstává zpětně kompatibilní.
        var request = new CreateTodoItemRequest { UserId = "jan.novak", Title = "Úkol" };

        Assert.Null(request.ToEntity(Now).DueAtUtc);
    }

    [Fact]
    public void ToEntity_EachCallGeneratesDifferentId()
    {
        var request = new CreateTodoItemRequest { UserId = "jan.novak", Title = "Úkol" };

        Assert.NotEqual(request.ToEntity(Now).Id, request.ToEntity(Now).Id);
    }

    [Fact]
    public void ToEntity_TrimsUserIdTitleAndDescription()
    {
        var request = new CreateTodoItemRequest { UserId = "  jan.novak  ", Title = "  Úkol  ", Description = "  Popis  " };

        var entity = request.ToEntity(Now);

        Assert.Equal("jan.novak", entity.UserId);
        Assert.Equal("Úkol", entity.Title);
        Assert.Equal("Popis", entity.Description);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ToEntity_BlankDescription_BecomesNull(string? description)
    {
        var request = new CreateTodoItemRequest { UserId = "jan.novak", Title = "Úkol", Description = description };

        Assert.Null(request.ToEntity(Now).Description);
    }

    #endregion

    #region ToEntities (opakovaný úkol)

    private static readonly DateTimeOffset FirstDue = new(2026, 10, 26, 9, 0, 0, TimeSpan.Zero);

    private static CreateRepeatingTodoItemRequest CreateRepeatingRequest(int repeatCount = 3) => new()
    {
        UserId = "  jan.novak  ",
        Title = "  Týdenní report  ",
        Description = "  Shrnout týden.  ",
        Priority = TodoPriority.High,
        FirstDueAtUtc = FirstDue,
        RepeatCount = repeatCount
    };

    [Fact]
    public void ToEntities_CreatesFirstOccurrencePlusRepeatCount()
    {
        var entities = CreateRepeatingRequest(repeatCount: 3).ToEntities(Now);

        Assert.Equal(4, entities.Count);
    }

    [Fact]
    public void ToEntities_EachOccurrenceIsDueOneWeekAfterThePrevious()
    {
        var entities = CreateRepeatingRequest(repeatCount: 3).ToEntities(Now);

        Assert.Equal(
            [FirstDue, FirstDue.AddDays(7), FirstDue.AddDays(14), FirstDue.AddDays(21)],
            entities.Select(entity => entity.DueAtUtc));
    }

    [Fact]
    public void ToEntities_EveryOccurrenceBelongsToTheUser()
    {
        var entities = CreateRepeatingRequest().ToEntities(Now);

        Assert.All(entities, entity => Assert.Equal("jan.novak", entity.UserId));
    }

    [Fact]
    public void ToEntities_EachOccurrenceHasItsOwnId()
    {
        var entities = CreateRepeatingRequest().ToEntities(Now);

        Assert.All(entities, entity => Assert.NotEqual(Guid.Empty, entity.Id));
        Assert.Equal(entities.Count, entities.Select(entity => entity.Id).Distinct().Count());
    }

    [Fact]
    public void ToEntities_CopiesNormalizedTaskFieldsToEveryOccurrence()
    {
        var entities = CreateRepeatingRequest().ToEntities(Now);

        Assert.All(entities, entity =>
        {
            Assert.Equal("Týdenní report", entity.Title);
            Assert.Equal("Shrnout týden.", entity.Description);
            Assert.Equal(TodoItemPriority.High, entity.Priority);
        });
    }

    [Fact]
    public void ToEntities_EveryOccurrenceStartsIncompleteAndStampedWithGivenTime()
    {
        var entities = CreateRepeatingRequest().ToEntities(Now);

        Assert.All(entities, entity =>
        {
            Assert.False(entity.IsCompleted);
            Assert.Null(entity.CompletedAtUtc);
            Assert.Equal(Now, entity.CreatedAtUtc);
            Assert.Equal(Now, entity.UpdatedAtUtc);
        });
    }

    [Fact]
    public void ToEntities_MissingFirstDueDate_Throws()
    {
        // Validace v API to zachytí dřív; mapper jen nesmí tiše vytvořit úkoly bez termínu.
        var request = CreateRepeatingRequest() with { FirstDueAtUtc = null };

        Assert.Throws<ArgumentException>(() => request.ToEntities(Now));
    }

    #endregion

    #region ApplyTo

    [Fact]
    public void ApplyTo_OverwritesEditableFieldsAndNormalizesThem()
    {
        var entity = CreateEntity();
        var request = new UpdateTodoItemRequest
        {
            Title = "  Nový název  ",
            Description = "  Nový popis  ",
            Priority = TodoPriority.Low
        };

        entity = request.ApplyTo(entity, Now);

        Assert.Equal("Nový název", entity.Title);
        Assert.Equal("Nový popis", entity.Description);
        Assert.Equal(TodoItemPriority.Low, entity.Priority);
        Assert.Equal(Now, entity.UpdatedAtUtc);
    }

    [Fact]
    public void ApplyTo_KeepsTheUser()
    {
        var entity = CreateEntity();

        entity = new UpdateTodoItemRequest { Title = "Úkol" }.ApplyTo(entity, Now);

        Assert.Equal("jan.novak", entity.UserId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ApplyTo_BlankDescription_ClearsDescription(string? description)
    {
        var entity = CreateEntity();

        entity = new UpdateTodoItemRequest { Title = "Úkol", Description = description }.ApplyTo(entity, Now);

        Assert.Null(entity.Description);
    }

    [Fact]
    public void ApplyTo_KeepsIdentityAndCreationTime()
    {
        var entity = CreateEntity();
        var originalId = entity.Id;

        entity = new UpdateTodoItemRequest { Title = "Úkol" }.ApplyTo(entity, Now);

        Assert.Equal(originalId, entity.Id);
        Assert.Equal(CreatedAt, entity.CreatedAtUtc);
    }

    [Fact]
    public void ApplyTo_CompletedFlag_SetsCompletionTime()
    {
        var entity = CreateEntity(isCompleted: false);

        entity = new UpdateTodoItemRequest { Title = "Úkol", IsCompleted = true }.ApplyTo(entity, Now);

        Assert.True(entity.IsCompleted);
        Assert.Equal(Now, entity.CompletedAtUtc);
    }

    #endregion

    #region Complete a Reopen

    [Fact]
    public void Complete_OpenItem_SetsCompletionTimeToNow()
    {
        var entity = CreateEntity(isCompleted: false);

        entity = entity.Complete(Now);

        Assert.True(entity.IsCompleted);
        Assert.Equal(Now, entity.CompletedAtUtc);
    }

    [Fact]
    public void Complete_AlreadyCompletedItem_KeepsOriginalCompletionTime()
    {
        // Opakované POST /complete (nebo PUT s IsCompleted = true) nesmí přepsat,
        // kdy byl úkol skutečně dokončen.
        var entity = CreateEntity(isCompleted: true);
        var originalCompletedAt = entity.CompletedAtUtc;

        entity = entity.Complete(Now);

        Assert.Equal(originalCompletedAt, entity.CompletedAtUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reopen_AnyItem_ClearsCompletionTime(bool wasCompleted)
    {
        var entity = CreateEntity(isCompleted: wasCompleted);

        entity = entity.Reopen(Now);

        Assert.False(entity.IsCompleted);
        Assert.Null(entity.CompletedAtUtc);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void CompleteOrReopen_AnyTransition_UpdatesAuditTime(bool wasCompleted, bool isCompleted)
    {
        var entity = CreateEntity(wasCompleted);

        entity = isCompleted ? entity.Complete(Now) : entity.Reopen(Now);

        Assert.Equal(Now, entity.UpdatedAtUtc);
    }

    #endregion

    #region Priorita

    [Theory]
    [InlineData(TodoItemPriority.Low, TodoPriority.Low)]
    [InlineData(TodoItemPriority.Normal, TodoPriority.Normal)]
    [InlineData(TodoItemPriority.High, TodoPriority.High)]
    public void ToDto_EveryPriority_MapsToSameNamedValue(TodoItemPriority priority, TodoPriority expected)
    {
        Assert.Equal(expected, priority.ToDto());
    }

    [Theory]
    [InlineData(TodoPriority.Low, TodoItemPriority.Low)]
    [InlineData(TodoPriority.Normal, TodoItemPriority.Normal)]
    [InlineData(TodoPriority.High, TodoItemPriority.High)]
    public void ToEntity_EveryPriority_MapsToSameNamedValue(TodoPriority priority, TodoItemPriority expected)
    {
        Assert.Equal(expected, priority.ToEntity());
    }

    [Fact]
    public void PriorityEnums_BothLayers_HaveSameNamesAndValues()
    {
        // Pojistka: přibude-li hodnota jen v jednom výčtu, převod by pro ni vyhodil výjimku.
        Assert.Equal(Enum.GetNames<TodoPriority>(), Enum.GetNames<TodoItemPriority>());
        Assert.Equal(
            Enum.GetValues<TodoPriority>().Select(value => (int)value),
            Enum.GetValues<TodoItemPriority>().Select(value => (int)value));
    }

    [Fact]
    public void ToDto_UnknownPriority_ThrowsArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ((TodoItemPriority)99).ToDto());
    }

    [Fact]
    public void ToEntity_UnknownPriority_ThrowsArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ((TodoPriority)99).ToEntity());
    }

    #endregion
}

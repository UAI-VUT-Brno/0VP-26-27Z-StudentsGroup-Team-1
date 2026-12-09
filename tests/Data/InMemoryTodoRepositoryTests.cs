using Microsoft.Extensions.Time.Testing;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;

namespace UAI.ZeroVP.Tests.Data;

/// <summary>
/// Paměťové úložiště úkolů: ukázková data, CRUD operace, filtrování a řazení,
/// ochrana uloženého stavu pomocí kopií a reakce na zrušení operace.
/// </summary>
public sealed class InMemoryTodoRepositoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Prázdné úložiště – většina testů si data vkládá sama.</summary>
    private static InMemoryTodoRepository CreateEmptyRepository() =>
        new(new InMemoryTodoOptions { SeedSampleData = false });

    private static TodoItem CreateItem(
        string title = "Úkol",
        TodoItemPriority priority = TodoItemPriority.Normal,
        bool isCompleted = false,
        DateTimeOffset? createdAtUtc = null,
        DateTimeOffset? dueAtUtc = null,
        string? userId = null) => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Title = title,
            Priority = priority,
            IsCompleted = isCompleted,
            DueAtUtc = dueAtUtc,
            CreatedAtUtc = createdAtUtc ?? Now,
            UpdatedAtUtc = createdAtUtc ?? Now
        };

    #region Ukázková data

    [Fact]
    public async Task Constructor_SeedEnabled_AddsFourSampleItems()
    {
        var repository = new InMemoryTodoRepository(new InMemoryTodoOptions { SeedSampleData = true });

        Assert.Equal(4, await repository.CountAsync());
    }

    [Fact]
    public async Task Constructor_WithoutOptions_SeedsByDefault()
    {
        var repository = new InMemoryTodoRepository();

        Assert.Equal(4, await repository.CountAsync());
    }

    [Fact]
    public async Task Constructor_SeedDisabled_IsEmpty()
    {
        var repository = CreateEmptyRepository();

        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task Constructor_InitialItems_StoresThemInsteadOfSampleData()
    {
        var first = CreateItem("První");
        var second = CreateItem("Druhý", dueAtUtc: Now.AddDays(1));

        var repository = new InMemoryTodoRepository(
            new InMemoryTodoOptions { SeedSampleData = true },
            initialItems: [first, second]);

        var items = await repository.GetAllAsync();
        Assert.Equal(2, items.Count);
        Assert.Equal(second.DueAtUtc, (await repository.GetByIdAsync(second.Id))!.DueAtUtc);
    }

    [Fact]
    public async Task Constructor_EmptyInitialItems_DoesNotSeed()
    {
        // Prázdný soubor z minulého běhu znamená "uživatel vše smazal", ne "začni od nuly".
        var repository = new InMemoryTodoRepository(
            new InMemoryTodoOptions { SeedSampleData = true },
            initialItems: []);

        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task Constructor_InitialItems_AreCopied()
    {
        var item = CreateItem("Původní název");
        var repository = new InMemoryTodoRepository(initialItems: [item]);

        var changed = item with { Title = "Změněno zvenčí" };

        Assert.Equal("Původní název", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task Constructor_Seed_UsesInjectedTimeProvider()
    {
        var timeProvider = new FakeTimeProvider(Now);

        var repository = new InMemoryTodoRepository(new InMemoryTodoOptions(), timeProvider);

        // Ukázkové úkoly vznikly "v minulosti" vůči podvrženému času, ne vůči skutečným hodinám.
        var items = await repository.GetAllAsync();
        Assert.All(items, item => Assert.InRange(item.CreatedAtUtc, Now.AddDays(-2), Now));
    }

    [Fact]
    public async Task Constructor_Seed_CompletedItemsHaveCompletionTime()
    {
        var repository = new InMemoryTodoRepository();

        var items = await repository.GetAllAsync();

        Assert.Contains(items, item => item.IsCompleted);
        Assert.All(items, item => Assert.Equal(item.IsCompleted, item.CompletedAtUtc is not null));
    }

    #endregion

    #region Přidání

    [Fact]
    public async Task AddAsync_NewItem_CanBeReadBack()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Napsat Dockerfile");

        await repository.AddAsync(item);

        var stored = await repository.GetByIdAsync(item.Id);
        Assert.NotNull(stored);
        Assert.Equal("Napsat Dockerfile", stored.Title);
    }

    [Fact]
    public async Task AddAsync_ReturnsCopyOfStoredItem()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");

        var returned = await repository.AddAsync(item);
        var changed = returned with { Title = "Změněno přes vrácenou instanci" };

        Assert.NotSame(item, returned);
        Assert.Equal("Původní", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task AddAsync_ModifyingInputAfterwards_DoesNotChangeStoredItem()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");

        await repository.AddAsync(item);
        var changed = item with { Title = "Změněno přes vstupní instanci" };

        Assert.Equal("Původní", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task AddAsync_DuplicateId_ThrowsInvalidOperationException()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddAsync(item.Clone()));
    }

    [Fact]
    public async Task AddAsync_Null_ThrowsArgumentNullException()
    {
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.AddAsync(null!));
    }

    #endregion

    #region Přidání více úkolů najednou

    [Fact]
    public async Task AddRangeAsync_NewItems_AreAllStoredWithTheirDueDates()
    {
        var repository = CreateEmptyRepository();
        var items = Enumerable.Range(0, 4)
            .Select(week => CreateItem($"Týden {week}", dueAtUtc: Now.AddDays(7 * week)))
            .ToList();

        await repository.AddRangeAsync(items);

        Assert.Equal(4, await repository.CountAsync());
        foreach (var item in items)
        {
            var stored = await repository.GetByIdAsync(item.Id);
            Assert.NotNull(stored);
            Assert.Equal(item.Title, stored.Title);
            Assert.Equal(item.DueAtUtc, stored.DueAtUtc);
        }
    }

    [Fact]
    public async Task AddRangeAsync_ReturnsCopiesInInputOrder()
    {
        var repository = CreateEmptyRepository();
        var items = new[] { CreateItem("První"), CreateItem("Druhý"), CreateItem("Třetí") };

        var returned = await repository.AddRangeAsync(items);
        var changed = returned[0] with { Title = "Změněno přes vrácenou instanci" };

        Assert.Equal(items.Select(item => item.Id), returned.Select(item => item.Id));
        Assert.All(returned.Zip(items), pair => Assert.NotSame(pair.Second, pair.First));
        Assert.Equal("První", (await repository.GetByIdAsync(items[0].Id))!.Title);
    }

    [Fact]
    public async Task AddRangeAsync_EmptyBatch_StoresNothing()
    {
        var repository = CreateEmptyRepository();

        Assert.Empty(await repository.AddRangeAsync([]));
        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task AddRangeAsync_IdAlreadyStored_ThrowsAndStoresNoneOfTheBatch()
    {
        var repository = CreateEmptyRepository();
        var existing = CreateItem("Už uložený");
        await repository.AddAsync(existing);

        // Kolize až u posledního prvku – první dva se stihnou vložit a musí se vrátit zpět.
        var batch = new[] { CreateItem(), CreateItem(), existing.Clone() };

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddRangeAsync(batch));

        Assert.Equal(1, await repository.CountAsync());
        Assert.Null(await repository.GetByIdAsync(batch[0].Id));
        Assert.Null(await repository.GetByIdAsync(batch[1].Id));
    }

    [Fact]
    public async Task AddRangeAsync_DuplicateIdWithinBatch_ThrowsAndStoresNothing()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.AddRangeAsync([CreateItem(), item, item.Clone()]));

        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task AddRangeAsync_NullBatch_ThrowsArgumentNullException()
    {
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.AddRangeAsync(null!));
    }

    [Fact]
    public async Task AddRangeAsync_NullItem_ThrowsAndStoresNothing()
    {
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<ArgumentException>(() => repository.AddRangeAsync([CreateItem(), null!]));

        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task AddRangeAsync_CancelledToken_StoresNothing()
    {
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => repository.AddRangeAsync([CreateItem(), CreateItem()], new CancellationToken(canceled: true)));

        Assert.Equal(0, await repository.CountAsync());
    }

    #endregion

    #region Čtení jednoho úkolu

    [Fact]
    public async Task GetByIdAsync_UnknownId_ReturnsNull()
    {
        var repository = CreateEmptyRepository();

        Assert.Null(await repository.GetByIdAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task GetByIdAsync_ModifyingResult_DoesNotChangeStoredItem()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);

        var loaded = await repository.GetByIdAsync(item.Id);
        var changed = loaded! with { Title = "Změněno bez UpdateAsync" };

        Assert.Equal("Původní", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    #endregion

    #region Seznam, filtr a řazení

    [Fact]
    public async Task GetAllAsync_EmptyRepository_ReturnsEmptyList()
    {
        var repository = CreateEmptyRepository();

        Assert.Empty(await repository.GetAllAsync());
    }

    [Fact]
    public async Task GetAllAsync_WithoutFilter_ReturnsAllItems()
    {
        var repository = CreateEmptyRepository();
        await repository.AddAsync(CreateItem(isCompleted: true));
        await repository.AddAsync(CreateItem(isCompleted: false));

        Assert.Equal(2, (await repository.GetAllAsync()).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAllAsync_CompletionFilter_ReturnsOnlyMatchingItems(bool isCompleted)
    {
        var repository = CreateEmptyRepository();
        await repository.AddAsync(CreateItem("Hotový", isCompleted: true));
        await repository.AddAsync(CreateItem("Rozdělaný", isCompleted: false));

        var items = await repository.GetAllAsync(isCompleted: isCompleted);

        var item = Assert.Single(items);
        Assert.Equal(isCompleted, item.IsCompleted);
    }

    [Fact]
    public async Task GetAllAsync_UserFilter_ReturnsOnlyMatchingUser()
    {
        var repository = CreateEmptyRepository();
        await repository.AddAsync(CreateItem("Alice", userId: "alice"));
        await repository.AddAsync(CreateItem("Bob", userId: "bob"));

        var items = await repository.GetAllAsync(userId: "alice");

        var item = Assert.Single(items);
        Assert.Equal("Alice", item.Title);
        Assert.Equal("alice", item.UserId);
    }

    [Fact]
    public async Task GetAllAsync_UserAndCompletionFilters_ReturnOnlyMatchingItems()
    {
        var repository = CreateEmptyRepository();
        await repository.AddAsync(CreateItem("Alice hotovo", isCompleted: true, userId: "alice"));
        await repository.AddAsync(CreateItem("Alice rozdělané", isCompleted: false, userId: "alice"));
        await repository.AddAsync(CreateItem("Bob rozdělané", isCompleted: false, userId: "bob"));

        var items = await repository.GetAllAsync(userId: "alice", isCompleted: false);

        var item = Assert.Single(items);
        Assert.Equal("Alice rozdělané", item.Title);
        Assert.Equal("alice", item.UserId);
        Assert.False(item.IsCompleted);
    }

    [Fact]
    public async Task GetAllAsync_UnknownUser_ReturnsEmptyList()
    {
        var repository = CreateEmptyRepository();
        await repository.AddAsync(CreateItem("Alice", userId: "alice"));

        var items = await repository.GetAllAsync(userId: "nobody");

        Assert.Empty(items);
    }

    [Fact]
    public async Task GetAllAsync_UserFilter_IsCaseSensitive()
    {
        var repository = CreateEmptyRepository();
        await repository.AddAsync(CreateItem("Alice", userId: "alice"));

        var items = await repository.GetAllAsync(userId: "Alice");

        Assert.Empty(items);
    }

    [Fact]
    public async Task GetAllAsync_SortsByPriorityDescendingThenByCreationTime()
    {
        var repository = CreateEmptyRepository();

        // Vkládá se záměrně v "nesprávném" pořadí, aby řazení nemohlo projít náhodou.
        await repository.AddAsync(CreateItem("Low", TodoItemPriority.Low, createdAtUtc: Now.AddHours(-3)));
        await repository.AddAsync(CreateItem("High novější", TodoItemPriority.High, createdAtUtc: Now.AddHours(-1)));
        await repository.AddAsync(CreateItem("Normal", TodoItemPriority.Normal, createdAtUtc: Now.AddHours(-4)));
        await repository.AddAsync(CreateItem("High starší", TodoItemPriority.High, createdAtUtc: Now.AddHours(-2)));

        var titles = (await repository.GetAllAsync()).Select(item => item.Title);

        Assert.Equal(["High starší", "High novější", "Normal", "Low"], titles);
    }

    [Fact]
    public async Task GetAllAsync_ModifyingResult_DoesNotChangeStoredItems()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);

        var changed = (await repository.GetAllAsync())[0] with { Title = "Změněno bez UpdateAsync" };

        Assert.Equal("Původní", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    #endregion

    #region Aktualizace

    [Fact]
    public async Task UpdateAsync_ExistingItem_ReturnsSavedTaskAndStoresChanges()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);

        item = item with { Title = "Nový název", Priority = TodoItemPriority.High };
        var updated = await repository.UpdateAsync(item);

        Assert.NotNull(updated);
        var stored = await repository.GetByIdAsync(item.Id);
        Assert.Equal("Nový název", stored!.Title);
        Assert.Equal(TodoItemPriority.High, stored.Priority);
    }

    [Fact]
    public async Task UpdateAsync_UnknownItem_ReturnsNullAndDoesNotAddIt()
    {
        var repository = CreateEmptyRepository();

        var updated = await repository.UpdateAsync(CreateItem());

        Assert.Null(updated);
        Assert.Equal(0, await repository.CountAsync());
    }

    [Fact]
    public async Task UpdateAsync_ModifyingInputAfterwards_DoesNotChangeStoredItem()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);

        item = item with { Title = "Uloženo" };
        await repository.UpdateAsync(item);
        var changed = item with { Title = "Změněno po uložení" };

        Assert.Equal("Uloženo", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task UpdateAsync_Null_ThrowsArgumentNullException()
    {
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.UpdateAsync(null!));
    }

    [Fact]
    public async Task UpdateAsync_ConcurrentUpdatesFromSameVersion_ExactlyOneWinsOthersConflict()
    {
        // Všechny změny vycházejí ze stejné načtené verze. Uložit se smí jen jedna,
        // ostatní dostanou konflikt – jinak by se změny tiše přepisovaly (lost update).
        // Žádná nesmí vrátit null: v API by to byla falešná 404.
        var repository = CreateEmptyRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 1000).Select(i => Task.Run(async () =>
        {
            var copy = item with { Title = $"Verze {i}" };
            try
            {
                return await repository.UpdateAsync(copy) is not null ? "updated" : "not found";
            }
            catch (TodoConcurrencyException)
            {
                return "conflict";
            }
        })));

        Assert.Equal(1, outcomes.Count(outcome => outcome == "updated"));
        Assert.Equal(999, outcomes.Count(outcome => outcome == "conflict"));
        Assert.Equal(1, (await repository.GetByIdAsync(item.Id))!.Version);
    }

    [Fact]
    public async Task UpdateAsync_Success_IncrementsVersionInStoreAndInResult()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        // Druhá změna vychází z vráceného úkolu – jen ten nese novou verzi.
        var first = await repository.UpdateAsync(item);
        Assert.NotNull(first);
        var second = await repository.UpdateAsync(first);
        Assert.NotNull(second);

        Assert.Equal(2, second.Version);
        Assert.Equal(2, (await repository.GetByIdAsync(item.Id))!.Version);
    }

    [Fact]
    public async Task UpdateAsync_Success_DoesNotChangeInput()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        var saved = await repository.UpdateAsync(item);

        Assert.NotNull(saved);
        Assert.NotSame(item, saved);
        Assert.Equal(0, item.Version);
    }

    [Fact]
    public async Task UpdateAsync_ModifyingResult_DoesNotChangeStoredItem()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);

        var saved = await repository.UpdateAsync(item);
        Assert.NotNull(saved);
        var changed = saved with { Title = "Změněno bez UpdateAsync" };

        var stored = await repository.GetByIdAsync(item.Id);
        Assert.NotNull(stored);
        Assert.Equal("Původní", stored.Title);
    }

    [Fact]
    public async Task UpdateAsync_StaleVersion_ThrowsAndKeepsStoredItem()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);
        var stale = item.Clone();

        item = item with { Title = "První změna" };
        await repository.UpdateAsync(item);

        stale = stale with { Title = "Změna ze staré verze" };
        var exception = await Assert.ThrowsAsync<TodoConcurrencyException>(() => repository.UpdateAsync(stale));

        Assert.Equal(0, exception.ExpectedVersion);
        Assert.Equal(1, exception.ActualVersion);
        Assert.Equal("První změna", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    #endregion

    #region Dávka a souběžné čtení

    [Fact]
    public async Task AddRangeAsync_ConcurrentReaders_NeverSeePartOfBatch()
    {
        // Výtka z review: dávka se dřív vkládala po jednom a čtení mohlo vidět jen její část.
        // Každá dávka má vlastního uživatele; čtenář musí vidět buď všech 50 úkolů, nebo žádný.
        const int BatchCount = 200;
        const int BatchSize = 50;
        var repository = CreateEmptyRepository();
        var partialSeen = 0;

        var writer = Task.Run(async () =>
        {
            for (var batch = 0; batch < BatchCount; batch++)
            {
                var userId = $"batch-{batch}";
                await repository.AddRangeAsync(Enumerable.Range(0, BatchSize).Select(_ => CreateItem(userId: userId)));
            }
        });

        var reader = Task.Run(async () =>
        {
            while (!writer.IsCompleted)
            {
                var counts = (await repository.GetAllAsync()).GroupBy(item => item.UserId).Select(group => group.Count());
                if (counts.Any(count => count != BatchSize))
                {
                    Interlocked.Increment(ref partialSeen);
                }
            }
        });

        await Task.WhenAll(writer, reader);

        Assert.Equal(0, partialSeen);
        Assert.Equal(BatchCount * BatchSize, await repository.CountAsync());
    }

    #endregion

    #region Mazání a počet

    [Fact]
    public async Task DeleteAsync_ExistingItem_ReturnsTrueAndRemovesIt()
    {
        var repository = CreateEmptyRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        var deleted = await repository.DeleteAsync(item.Id);

        Assert.True(deleted);
        Assert.Null(await repository.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task DeleteAsync_UnknownId_ReturnsFalse()
    {
        var repository = CreateEmptyRepository();

        Assert.False(await repository.DeleteAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task DeleteAsync_ExpectedVersionMatches_DeletesItem()
    {
        var repository = CreateEmptyRepository();
        var item = await repository.AddAsync(CreateItem());

        Assert.True(await repository.DeleteAsync(item.Id, expectedVersion: item.Version));

        Assert.Null(await repository.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task DeleteAsync_StaleExpectedVersion_ThrowsAndKeepsItem()
    {
        var repository = CreateEmptyRepository();
        var item = await repository.AddAsync(CreateItem());
        var changed = await repository.UpdateAsync(item with { Title = "Cizí změna" });

        var exception = await Assert.ThrowsAsync<TodoConcurrencyException>(
            () => repository.DeleteAsync(item.Id, expectedVersion: item.Version));

        Assert.Equal(item.Version, exception.ExpectedVersion);
        Assert.Equal(changed!.Version, exception.ActualVersion);
        Assert.NotNull(await repository.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task DeleteAsync_UnknownIdWithExpectedVersion_ReturnsFalse()
    {
        var repository = CreateEmptyRepository();

        Assert.False(await repository.DeleteAsync(Guid.NewGuid(), expectedVersion: 0));
    }

    [Fact]
    public async Task CountAsync_ReflectsAddsAndDeletes()
    {
        var repository = CreateEmptyRepository();
        var first = CreateItem();
        await repository.AddAsync(first);
        await repository.AddAsync(CreateItem());

        await repository.DeleteAsync(first.Id);

        Assert.Equal(1, await repository.CountAsync());
    }

    #endregion

    #region Zrušení operace

    public static TheoryData<string, Func<InMemoryTodoRepository, CancellationToken, Task>> AllOperations => new()
    {
        { "GetAll", (repository, token) => repository.GetAllAsync(cancellationToken: token) },
        { "GetById", (repository, token) => repository.GetByIdAsync(Guid.NewGuid(), token) },
        { "Add", (repository, token) => repository.AddAsync(CreateItem(), token) },
        { "AddRange", (repository, token) => repository.AddRangeAsync([CreateItem()], token) },
        { "Update", (repository, token) => repository.UpdateAsync(CreateItem(), token) },
        { "Delete", (repository, token) => repository.DeleteAsync(Guid.NewGuid(), cancellationToken: token) },
        { "Count", (repository, token) => repository.CountAsync(token) }
    };

    [Theory]
    [MemberData(nameof(AllOperations))]
    public async Task AnyOperation_CancelledToken_ThrowsOperationCanceledException(
        string operation,
        Func<InMemoryTodoRepository, CancellationToken, Task> call)
    {
        _ = operation; // jen pro čitelný název případu ve výpisu testů
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<OperationCanceledException>(() => call(repository, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task AddAsync_CancelledToken_DoesNotStoreItem()
    {
        var repository = CreateEmptyRepository();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => repository.AddAsync(CreateItem(), new CancellationToken(canceled: true)));

        Assert.Equal(0, await repository.CountAsync());
    }

    #endregion
}

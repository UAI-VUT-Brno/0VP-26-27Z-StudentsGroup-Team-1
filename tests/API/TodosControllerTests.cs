using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using UAI.ZeroVP.API.Controllers;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.DTO;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// Chování REST kontroleru: status kódy, obsah odpovědí a dopad na úložiště.
/// Kontroler se volá přímo (bez HTTP) nad skutečným paměťovým repozitářem;
/// validaci vstupu obstarává ASP.NET Core ještě před kontrolerem, viz testy DTO.
/// </summary>
public sealed class TodosControllerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryTodoRepository _repository = new(new InMemoryTodoOptions { SeedSampleData = false });
    private readonly FakeTimeProvider _timeProvider = new(Now);

    private TodosController CreateController(ITodoRepository? repository = null) =>
        new(repository ?? _repository, _timeProvider, NullLogger<TodosController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

    private async Task<TodoItem> AddItemAsync(
    string title = "Úkol",
    TodoItemPriority priority = TodoItemPriority.Normal,
    bool isCompleted = false,
    string? userId = null) =>
    await _repository.AddAsync(new TodoItem
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Title = title,
        Priority = priority,
        IsCompleted = isCompleted,
        CreatedAtUtc = Now.AddDays(-1),
        CompletedAtUtc = isCompleted ? Now.AddHours(-1) : null,
        UpdatedAtUtc = Now.AddDays(-1)
    });

    /// <summary>Kontroler s hlavičkou <c>If-Match</c> v požadavku.</summary>
    private TodosController CreateControllerWithIfMatch(string ifMatch, ITodoRepository? repository = null)
    {
        var controller = CreateController(repository);
        controller.Request.Headers.IfMatch = ifMatch;

        return controller;
    }

    /// <summary>Ověří odpověď 412 Precondition Failed ve formátu ProblemDetails.</summary>
    private static void AssertPreconditionFailed(IActionResult? result)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, objectResult.StatusCode);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, Assert.IsType<ProblemDetails>(objectResult.Value).Status);
    }

    /// <summary>Ověří odpověď 200 OK a vrátí její obsah.</summary>
    private static T AssertOk<T>(ActionResult<T> result)
    {
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        return Assert.IsAssignableFrom<T>(ok.Value);
    }

    /// <summary>Ověří jednotnou odpověď 404 ve formátu ProblemDetails.</summary>
    private static void AssertNotFoundProblem(IActionResult? result, Guid id)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, objectResult.StatusCode);

        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal(StatusCodes.Status404NotFound, problem.Status);
        Assert.Contains(id.ToString(), problem.Detail);
    }

    #region GET /api/todos

    [Fact]
    public async Task GetAll_ReturnsOkWithAllItemsAsDtos()
    {
        await AddItemAsync("Low", TodoItemPriority.Low);
        await AddItemAsync("High", TodoItemPriority.High);

        var items = AssertOk(await CreateController().GetAll(userId: null, isCompleted: null, skip: null, take: null, cancellationToken: CancellationToken.None));

        Assert.Equal(["High", "Low"], items.Select(item => item.Title));
    }

    [Fact]
    public async Task GetAll_EmptyRepository_ReturnsOkWithEmptyList()
    {
        var items = AssertOk(await CreateController().GetAll(userId: null, isCompleted: null, skip: null, take: null, cancellationToken: CancellationToken.None));

        Assert.Empty(items);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAll_CompletionFilter_IsPassedToRepository(bool isCompleted)
    {
        await AddItemAsync("Hotový", isCompleted: true);
        await AddItemAsync("Rozdělaný", isCompleted: false);

        var items = AssertOk(await CreateController().GetAll(userId: null, isCompleted: isCompleted, skip: null, take: null, cancellationToken: CancellationToken.None));

        Assert.Equal(isCompleted, Assert.Single(items).IsCompleted);
    }

    [Fact]
    public async Task GetAll_UserAndCompletionFilters_ArePassedToRepository()
    {
        await AddItemAsync("Alice hotovo", isCompleted: true, userId: "alice");
        await AddItemAsync("Alice rozdělané", isCompleted: false, userId: "alice");
        await AddItemAsync("Bob rozdělané", isCompleted: false, userId: "bob");

        var items = AssertOk(await CreateController().GetAll(
            userId: "alice",
            isCompleted: false,
            skip: null,
            take: null,
            cancellationToken: CancellationToken.None));

        var item = Assert.Single(items);
        Assert.Equal("Alice rozdělané", item.Title);
        Assert.Equal("alice", item.UserId);
        Assert.False(item.IsCompleted);
    }

    #endregion

    #region GET /api/todos/{id}

    [Fact]
    public async Task GetById_ExistingItem_ReturnsOkWithDto()
    {
        var item = await AddItemAsync("Napsat Dockerfile");

        var dto = AssertOk(await CreateController().GetById(item.Id, CancellationToken.None));

        Assert.Equal(item.Id, dto.Id);
        Assert.Equal("Napsat Dockerfile", dto.Title);
    }

    [Fact]
    public async Task GetById_UnknownId_ReturnsNotFoundProblem()
    {
        var id = Guid.NewGuid();

        var result = await CreateController().GetById(id, CancellationToken.None);

        AssertNotFoundProblem(result.Result, id);
    }

    #endregion

    #region POST /api/todos

    [Fact]
    public async Task Create_ReturnsCreatedWithRouteToNewItem()
    {
        var request = new CreateTodoItemRequest { Title = "Nový úkol", Priority = TodoPriority.High };

        var result = await CreateController().Create(request, CancellationToken.None);

        // Z CreatedAtRoute sestaví ASP.NET Core hlavičku Location: /api/todos/{id}.
        var created = Assert.IsType<CreatedAtRouteResult>(result.Result);
        var dto = Assert.IsType<TodoItemDto>(created.Value);
        Assert.Equal(nameof(TodosController.GetById), created.RouteName);
        Assert.Equal(dto.Id, created.RouteValues!["id"]);
        Assert.Equal("Nový úkol", dto.Title);
        Assert.Equal(TodoPriority.High, dto.Priority);
    }

    [Fact]
    public async Task Create_StoresItemStampedWithCurrentTime()
    {
        var request = new CreateTodoItemRequest { Title = "  Nový úkol  " };

        var result = await CreateController().Create(request, CancellationToken.None);

        var dto = Assert.IsType<TodoItemDto>(Assert.IsType<CreatedAtRouteResult>(result.Result).Value);
        var stored = await _repository.GetByIdAsync(dto.Id);
        Assert.NotNull(stored);
        Assert.Equal("Nový úkol", stored.Title);
        Assert.Equal(Now, stored.CreatedAtUtc);
        Assert.False(stored.IsCompleted);
    }

    [Fact]
    public async Task Create_ReturnsItemWithoutDueDate()
    {
        var result = await CreateController().Create(new CreateTodoItemRequest { Title = "Úkol" }, CancellationToken.None);

        var dto = Assert.IsType<TodoItemDto>(Assert.IsType<CreatedAtRouteResult>(result.Result).Value);
        Assert.Null(dto.DueAtUtc);
    }

    [Fact]
    public async Task Create_LineBreaksFromClient_DoNotReachTheLog()
    {
        // Konec řádku v názvu nebo userId by do textového logu podstrčil falešný řádek.
        var logger = new FakeLogger<TodosController>();
        var controller = new TodosController(_repository, _timeProvider, logger)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var request = new CreateTodoItemRequest
        {
            UserId = "jan\r\n2026-10-27 [ERR] falešný řádek",
            Title = "Úkol\nfalešný řádek"
        };

        await controller.Create(request, CancellationToken.None);

        var message = logger.LatestRecord.Message;
        Assert.DoesNotContain('\n', message);
        Assert.DoesNotContain('\r', message);
        Assert.Contains("Úkol falešný řádek", message);
    }

    #endregion

    #region POST /api/todos/repeat

    private static readonly DateTimeOffset FirstDue = new(2026, 9, 7, 9, 0, 0, TimeSpan.Zero);

    private static CreateRepeatingTodoItemRequest CreateRepeatingRequest(int repeatCount = 3) => new()
    {
        Title = "Týdenní report",
        Description = "Shrnout týden.",
        Priority = TodoPriority.High,
        FirstDueAtUtc = FirstDue,
        RepeatCount = repeatCount
    };

    /// <summary>Ověří odpověď 201 Created a vrátí vytvořené výskyty.</summary>
    private static IReadOnlyList<TodoItemDto> AssertCreatedOccurrences(ActionResult<IReadOnlyList<TodoItemDto>> result)
    {
        var created = Assert.IsType<CreatedAtRouteResult>(result.Result);
        return Assert.IsAssignableFrom<IReadOnlyList<TodoItemDto>>(created.Value);
    }

    [Fact]
    public async Task CreateRepeating_ReturnsCreatedWithAllOccurrences()
    {
        var result = await CreateController().CreateRepeating(CreateRepeatingRequest(repeatCount: 3), CancellationToken.None);

        var occurrences = AssertCreatedOccurrences(result);
        Assert.Equal(
            [FirstDue, FirstDue.AddDays(7), FirstDue.AddDays(14), FirstDue.AddDays(21)],
            occurrences.Select(occurrence => occurrence.DueAtUtc));
        Assert.All(occurrences, occurrence =>
        {
            Assert.Equal("Týdenní report", occurrence.Title);
            Assert.Equal("Shrnout týden.", occurrence.Description);
            Assert.Equal(TodoPriority.High, occurrence.Priority);
            Assert.False(occurrence.IsCompleted);
            Assert.Equal(Now, occurrence.CreatedAtUtc);
        });
    }

    [Fact]
    public async Task CreateRepeating_LocationPointsToFirstOccurrence()
    {
        var result = await CreateController().CreateRepeating(CreateRepeatingRequest(), CancellationToken.None);

        var created = Assert.IsType<CreatedAtRouteResult>(result.Result);
        var occurrences = Assert.IsAssignableFrom<IReadOnlyList<TodoItemDto>>(created.Value);
        Assert.Equal(nameof(TodosController.GetById), created.RouteName);
        Assert.Equal(occurrences[0].Id, created.RouteValues!["id"]);
    }

    [Fact]
    public async Task CreateRepeating_StoresEveryOccurrence()
    {
        var occurrences = AssertCreatedOccurrences(
            await CreateController().CreateRepeating(CreateRepeatingRequest(repeatCount: 52), CancellationToken.None));

        Assert.Equal(53, await _repository.CountAsync());
        foreach (var occurrence in occurrences)
        {
            var stored = await _repository.GetByIdAsync(occurrence.Id);
            Assert.NotNull(stored);
            Assert.Equal(occurrence.DueAtUtc, stored.DueAtUtc);
        }
    }

    [Fact]
    public async Task CreateRepeating_OccurrencesAreIndependentTasks()
    {
        // Výskyty nejsou pravidlo opakování: dokončení ani smazání jednoho se ostatních nedotkne.
        var controller = CreateController();
        var occurrences = AssertCreatedOccurrences(
            await controller.CreateRepeating(CreateRepeatingRequest(repeatCount: 2), CancellationToken.None));

        await controller.Complete(occurrences[0].Id, CancellationToken.None);
        await controller.Delete(occurrences[1].Id, CancellationToken.None);

        Assert.True((await _repository.GetByIdAsync(occurrences[0].Id))!.IsCompleted);
        Assert.Null(await _repository.GetByIdAsync(occurrences[1].Id));
        var untouched = await _repository.GetByIdAsync(occurrences[2].Id);
        Assert.NotNull(untouched);
        Assert.False(untouched.IsCompleted);
    }

    #endregion

    #region PUT /api/todos/{id}

    [Fact]
    public async Task Update_ExistingItem_ReturnsOkAndStoresChanges()
    {
        var item = await AddItemAsync("Původní");
        var request = new UpdateTodoItemRequest { Title = "Nový název", Priority = TodoPriority.High };

        var dto = AssertOk(await CreateController().Update(item.Id, request, CancellationToken.None));

        Assert.Equal("Nový název", dto.Title);
        var stored = await _repository.GetByIdAsync(item.Id);
        Assert.Equal("Nový název", stored!.Title);
        Assert.Equal(TodoItemPriority.High, stored.Priority);
        Assert.Equal(Now, stored.UpdatedAtUtc);
    }

    [Fact]
    public async Task Update_MarkAsCompleted_SetsCompletionTime()
    {
        var item = await AddItemAsync();
        var request = new UpdateTodoItemRequest { Title = "Úkol", IsCompleted = true };

        var dto = AssertOk(await CreateController().Update(item.Id, request, CancellationToken.None));

        Assert.True(dto.IsCompleted);
        Assert.Equal(Now, dto.CompletedAtUtc);
    }

    [Fact]
    public async Task Update_UnknownId_ReturnsNotFoundAndDoesNotCreateItem()
    {
        var id = Guid.NewGuid();

        var result = await CreateController().Update(id, new UpdateTodoItemRequest { Title = "Úkol" }, CancellationToken.None);

        AssertNotFoundProblem(result.Result, id);
        Assert.Equal(0, await _repository.CountAsync());
    }

    [Fact]
    public async Task Update_ItemDeletedMeanwhile_ReturnsNotFound()
    {
        var item = await AddItemAsync();
        var controller = CreateController(new DeletedBeforeUpdateRepository(_repository));

        var result = await controller.Update(item.Id, new UpdateTodoItemRequest { Title = "Úkol" }, CancellationToken.None);

        AssertNotFoundProblem(result.Result, item.Id);
    }

    #endregion

    #region POST /api/todos/{id}/complete

    [Fact]
    public async Task Complete_OpenItem_ReturnsOkWithCompletionTime()
    {
        var item = await AddItemAsync(isCompleted: false);

        var dto = AssertOk(await CreateController().Complete(item.Id, CancellationToken.None));

        Assert.True(dto.IsCompleted);
        Assert.Equal(Now, dto.CompletedAtUtc);
        Assert.True((await _repository.GetByIdAsync(item.Id))!.IsCompleted);
    }

    [Fact]
    public async Task Complete_AlreadyCompletedItem_KeepsOriginalCompletionTime()
    {
        var item = await AddItemAsync(isCompleted: true);

        var dto = AssertOk(await CreateController().Complete(item.Id, CancellationToken.None));

        Assert.Equal(item.CompletedAtUtc, dto.CompletedAtUtc);
    }

    [Fact]
    public async Task Complete_SameItemTwice_ReturnsSameVersionBothTimes()
    {
        var item = await AddItemAsync(isCompleted: false);

        var first = AssertOk(await CreateController().Complete(item.Id, CancellationToken.None));
        var second = AssertOk(await CreateController().Complete(item.Id, CancellationToken.None));

        Assert.Equal(item.Version + 1, first.Version);
        Assert.Equal(first.Version, second.Version);
        Assert.Equal(first.Version, (await _repository.GetByIdAsync(item.Id))!.Version);
    }

    [Fact]
    public async Task Complete_UnknownId_ReturnsNotFoundProblem()
    {
        var id = Guid.NewGuid();

        var result = await CreateController().Complete(id, CancellationToken.None);

        AssertNotFoundProblem(result.Result, id);
    }

    [Fact]
    public async Task Complete_ItemDeletedMeanwhile_ReturnsNotFound()
    {
        var item = await AddItemAsync();
        var controller = CreateController(new DeletedBeforeUpdateRepository(_repository));

        var result = await controller.Complete(item.Id, CancellationToken.None);

        AssertNotFoundProblem(result.Result, item.Id);
    }

    #endregion

    #region PATCH /api/todos/{id}

    [Fact]
    public async Task Patch_CompleteOpenItem_ReturnsCompletedItemWithNewVersion()
    {
        var item = await AddItemAsync(isCompleted: false);

        var dto = AssertOk(await CreateController().Patch(
            item.Id, new PatchTodoItemRequest { IsCompleted = true }, CancellationToken.None));

        Assert.True(dto.IsCompleted);
        Assert.Equal(Now, dto.CompletedAtUtc);
        Assert.Equal(item.Version + 1, dto.Version);
        Assert.True((await _repository.GetByIdAsync(item.Id))!.IsCompleted);
    }

    [Fact]
    public async Task Patch_ReopenCompletedItem_ClearsCompletionTime()
    {
        var item = await AddItemAsync(isCompleted: true);

        var dto = AssertOk(await CreateController().Patch(
            item.Id, new PatchTodoItemRequest { IsCompleted = false }, CancellationToken.None));

        Assert.False(dto.IsCompleted);
        Assert.Null(dto.CompletedAtUtc);
        Assert.Null((await _repository.GetByIdAsync(item.Id))!.CompletedAtUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Patch_ItemAlreadyInRequestedState_KeepsVersion(bool isCompleted)
    {
        var item = await AddItemAsync(isCompleted: isCompleted);

        var dto = AssertOk(await CreateController().Patch(
            item.Id, new PatchTodoItemRequest { IsCompleted = isCompleted }, CancellationToken.None));

        Assert.Equal(item.Version, dto.Version);
        Assert.Equal(item.CompletedAtUtc, dto.CompletedAtUtc);
        Assert.Equal(item.Version, (await _repository.GetByIdAsync(item.Id))!.Version);
    }

    [Fact]
    public async Task Patch_UnknownId_ReturnsNotFoundProblem()
    {
        var id = Guid.NewGuid();

        var result = await CreateController().Patch(
            id, new PatchTodoItemRequest { IsCompleted = true }, CancellationToken.None);

        AssertNotFoundProblem(result.Result, id);
    }

    #endregion

    #region ETag a If-Match

    [Fact]
    public async Task GetById_ExistingItem_SetsETagWithVersion()
    {
        var item = await AddItemAsync();
        var controller = CreateController();

        AssertOk(await controller.GetById(item.Id, CancellationToken.None));

        Assert.Equal("\"0\"", controller.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task Create_NewItem_SetsETagOfVersionZero()
    {
        var controller = CreateController();

        await controller.Create(new CreateTodoItemRequest { UserId = "jan.novak", Title = "Úkol" }, CancellationToken.None);

        Assert.Equal("\"0\"", controller.Response.Headers.ETag.ToString());
    }

    [Theory]
    [InlineData("\"0\"")]
    [InlineData("*")]
    [InlineData("\"7\", \"0\"")]
    public async Task Update_IfMatchAdmitsCurrentVersion_ReturnsOkWithNewETag(string ifMatch)
    {
        var item = await AddItemAsync();
        var controller = CreateControllerWithIfMatch(ifMatch);

        var dto = AssertOk(await controller.Update(item.Id, new UpdateTodoItemRequest { Title = "Změna" }, CancellationToken.None));

        Assert.Equal(1, dto.Version);
        Assert.Equal("\"1\"", controller.Response.Headers.ETag.ToString());
    }

    [Theory]
    [InlineData("\"1\"")]
    [InlineData("W/\"0\"")]
    [InlineData("0")]
    public async Task Update_IfMatchDoesNotAdmitCurrentVersion_Returns412AndKeepsItem(string ifMatch)
    {
        var item = await AddItemAsync("Původní");

        var result = await CreateControllerWithIfMatch(ifMatch)
            .Update(item.Id, new UpdateTodoItemRequest { Title = "Změna" }, CancellationToken.None);

        AssertPreconditionFailed(result.Result);
        var stored = await _repository.GetByIdAsync(item.Id);
        Assert.Equal("Původní", stored!.Title);
        Assert.Equal(0, stored.Version);
    }

    [Fact]
    public async Task Update_IfMatchUnknownItem_Returns412()
    {
        var result = await CreateControllerWithIfMatch("*")
            .Update(Guid.NewGuid(), new UpdateTodoItemRequest { Title = "Změna" }, CancellationToken.None);

        AssertPreconditionFailed(result.Result);
    }

    [Fact]
    public async Task Update_IfMatchAndBodyVersionDisagree_Returns400()
    {
        var item = await AddItemAsync();

        var result = await CreateControllerWithIfMatch("\"0\"")
            .Update(item.Id, new UpdateTodoItemRequest { Title = "Změna", Version = 3 }, CancellationToken.None);

        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, objectResult.StatusCode);
        Assert.True(Assert.IsType<ValidationProblemDetails>(objectResult.Value).Errors.ContainsKey("If-Match"));
        Assert.Equal(0, (await _repository.GetByIdAsync(item.Id))!.Version);
    }

    [Fact]
    public async Task Update_ChangedBetweenLoadAndSaveWithIfMatch_Returns412()
    {
        var item = await AddItemAsync();
        var controller = CreateControllerWithIfMatch("\"0\"", new ChangedBeforeWriteRepository(_repository));

        var result = await controller.Update(item.Id, new UpdateTodoItemRequest { Title = "Změna" }, CancellationToken.None);

        AssertPreconditionFailed(result.Result);
    }

    [Fact]
    public async Task Update_ChangedBetweenLoadAndSaveWithoutIfMatch_Returns409()
    {
        var item = await AddItemAsync();
        var controller = CreateController(new ChangedBeforeWriteRepository(_repository));

        var result = await controller.Update(item.Id, new UpdateTodoItemRequest { Title = "Změna" }, CancellationToken.None);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status409Conflict, objectResult.StatusCode);
    }

    [Fact]
    public async Task Patch_IfMatchStaleETag_Returns412AndKeepsItem()
    {
        var item = await AddItemAsync(isCompleted: false);

        var result = await CreateControllerWithIfMatch("\"5\"")
            .Patch(item.Id, new PatchTodoItemRequest { IsCompleted = true }, CancellationToken.None);

        AssertPreconditionFailed(result.Result);
        Assert.False((await _repository.GetByIdAsync(item.Id))!.IsCompleted);
    }

    [Fact]
    public async Task Patch_IfMatchCurrentETag_ReturnsOkWithNewETag()
    {
        var item = await AddItemAsync(isCompleted: false);
        var controller = CreateControllerWithIfMatch("\"0\"");

        var dto = AssertOk(await controller.Patch(item.Id, new PatchTodoItemRequest { IsCompleted = true }, CancellationToken.None));

        Assert.True(dto.IsCompleted);
        Assert.Equal("\"1\"", controller.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task Complete_IfMatchSent_IsIgnored()
    {
        // Zastaralé /complete hlavičku If-Match nečte; podmíněnou změnu umí PATCH.
        var item = await AddItemAsync(isCompleted: false);

        var dto = AssertOk(await CreateControllerWithIfMatch("\"5\"").Complete(item.Id, CancellationToken.None));

        Assert.True(dto.IsCompleted);
    }

    [Fact]
    public async Task Delete_IfMatchCurrentETag_DeletesItem()
    {
        var item = await AddItemAsync();

        var result = await CreateControllerWithIfMatch("\"0\"").Delete(item.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(await _repository.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task Delete_IfMatchStaleETag_Returns412AndKeepsItem()
    {
        var item = await AddItemAsync();

        var result = await CreateControllerWithIfMatch("\"1\"").Delete(item.Id, CancellationToken.None);

        AssertPreconditionFailed(result);
        Assert.NotNull(await _repository.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task Delete_IfMatchUnknownItem_Returns412()
    {
        var result = await CreateControllerWithIfMatch("*").Delete(Guid.NewGuid(), CancellationToken.None);

        AssertPreconditionFailed(result);
    }

    [Fact]
    public async Task Delete_ChangedAfterIfMatchCheck_Returns412AndKeepsItem()
    {
        var item = await AddItemAsync();
        var controller = CreateControllerWithIfMatch("\"0\"", new ChangedBeforeWriteRepository(_repository));

        var result = await controller.Delete(item.Id, CancellationToken.None);

        AssertPreconditionFailed(result);
        Assert.NotNull(await _repository.GetByIdAsync(item.Id));
    }

    #endregion

    #region DELETE /api/todos/{id}

    [Fact]
    public async Task Delete_ExistingItem_ReturnsNoContentAndRemovesIt()
    {
        var item = await AddItemAsync();

        var result = await CreateController().Delete(item.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(await _repository.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task Delete_UnknownId_ReturnsNotFoundProblem()
    {
        var id = Guid.NewGuid();

        var result = await CreateController().Delete(id, CancellationToken.None);

        AssertNotFoundProblem(result, id);
    }

    #endregion

    /// <summary>
    /// Napodobí souběh: úkol mezi načtením a uložením smaže jiný požadavek.
    /// Kontroler ho načte, ale <c>UpdateAsync</c> už vrátí <c>null</c>.
    /// </summary>
    private sealed class DeletedBeforeUpdateRepository(ITodoRepository inner) : ITodoRepository
    {
        public Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default) =>
            inner.GetAllAsync(userId, isCompleted, cancellationToken);

        public Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            inner.GetByIdAsync(id, cancellationToken);

        public Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default) =>
            inner.AddAsync(item, cancellationToken);

        public Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default) =>
            inner.AddRangeAsync(items, cancellationToken);

        public async Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default)
        {
            await inner.DeleteAsync(item.Id, cancellationToken: cancellationToken);
            return await inner.UpdateAsync(item, cancellationToken);
        }

        public Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(id, expectedVersion, cancellationToken);

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            inner.CountAsync(cancellationToken);
    }

    /// <summary>
    /// Úložiště, ve kterém úkol těsně před zápisem změní "jiný požadavek" – pro ověření,
    /// že kontroler pak vrátí 409 nebo 412 místo tichého přepsání nebo smazání.
    /// </summary>
    private sealed class ChangedBeforeWriteRepository(ITodoRepository inner) : ITodoRepository
    {
        public Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default) =>
            inner.GetAllAsync(userId, isCompleted, cancellationToken);

        public Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            inner.GetByIdAsync(id, cancellationToken);

        public Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default) =>
            inner.AddAsync(item, cancellationToken);

        public Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default) =>
            inner.AddRangeAsync(items, cancellationToken);

        public async Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default)
        {
            await ChangeMeanwhileAsync(item.Id, cancellationToken);
            return await inner.UpdateAsync(item, cancellationToken);
        }

        public async Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default)
        {
            await ChangeMeanwhileAsync(id, cancellationToken);
            return await inner.DeleteAsync(id, expectedVersion, cancellationToken);
        }

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            inner.CountAsync(cancellationToken);

        private async Task ChangeMeanwhileAsync(Guid id, CancellationToken cancellationToken)
        {
            var current = await inner.GetByIdAsync(id, cancellationToken);
            if (current is not null)
            {
                await inner.UpdateAsync(current with { Title = "Změna z jiného požadavku" }, cancellationToken);
            }
        }
    }
}

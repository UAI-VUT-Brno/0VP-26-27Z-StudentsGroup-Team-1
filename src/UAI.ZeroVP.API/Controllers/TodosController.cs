using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using UAI.ZeroVP.API.Mapping;
using UAI.ZeroVP.API.OpenApi;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.DTO;

namespace UAI.ZeroVP.API.Controllers;

/// <summary>
/// REST rozhraní nad seznamem úkolů.
/// Kontroler zná pouze rozhraní <see cref="ITodoRepository"/> – nikoli to,
/// zda za ním stojí paměť, nebo soubor JSON sdílený několika instancemi.
/// </summary>
[ApiController]
[Route("api/todos")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/problem+json",
    Description = "Klient poslal příliš mnoho požadavků; má to zkusit znovu po době z hlavičky Retry-After.")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError, "application/problem+json",
    Description = "Neočekávaná chyba serveru.")]
public sealed class TodosController : ControllerBase
{
    /// <summary>Největší povolená velikost stránky v <c>GET /api/todos</c>.</summary>
    public const int MaxPageSize = 1000;

    private readonly ITodoRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TodosController> _logger;

    /// <summary>Vytvoří kontroler se závislostmi z DI kontejneru.</summary>
    public TodosController(ITodoRepository repository, TimeProvider timeProvider, ILogger<TodosController> logger)
    {
        _repository = repository;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Vrátí seznam úkolů, volitelně filtrovaný podle uživatele a stavu dokončení a stránkovaný.</summary>
    /// <remarks>
    /// Úkoly jsou seřazené od nejvyšší priority; při shodné prioritě od nejstaršího.
    /// Stránkování: <c>skip</c> přeskočí daný počet úkolů, <c>take</c> omezí počet vrácených.
    /// Bez nich vrátí všechny úkoly. Stránka kratší než <c>take</c> je poslední.
    /// </remarks>
    /// <param name="userId">Identifikátor uživatele; vynechání znamená bez filtru.</param>
    /// <param name="isCompleted">Filtr <c>true</c>/<c>false</c>; vynechání znamená bez filtru.</param>
    /// <param name="skip">Kolik úkolů od začátku seřazeného seznamu přeskočit; 0 nebo víc.</param>
    /// <param name="take">Kolik úkolů nejvýše vrátit, 1 až 1000; vynechání znamená všechny.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <response code="200">Seznam (stránka) úkolů seřazený podle priority a data vzniku.</response>
    /// <response code="400">Parametr <c>isCompleted</c> nemá hodnotu <c>true</c> ani <c>false</c>, nebo <c>skip</c>/<c>take</c> je mimo rozsah.</response>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<TodoItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<TodoItemDto>>> GetAll(
        [FromQuery] string? userId,
        [FromQuery] bool? isCompleted,
        [FromQuery, Range(0, int.MaxValue, ErrorMessage = "Parametr skip nesmí být záporný.")] int? skip,
        [FromQuery, Range(1, MaxPageSize, ErrorMessage = "Parametr take musí být {1} až {2}.")] int? take,
        CancellationToken cancellationToken)
    {
        var items = await _repository.GetAllAsync(
            userId: userId,
            isCompleted: isCompleted,
            cancellationToken: cancellationToken);

        IEnumerable<TodoItem> page = items;
        if (skip is { } skipCount)
        {
            page = page.Skip(skipCount);
        }

        if (take is { } takeCount)
        {
            page = page.Take(takeCount);
        }

        return Ok(page.Select(item => item.ToDto()).ToList());
    }

    /// <summary>Vrátí jeden úkol podle identifikátoru.</summary>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <response code="200">Nalezený úkol.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    [HttpGet("{id:guid}", Name = nameof(GetById))]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TodoItemDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _repository.GetByIdAsync(id, cancellationToken);

        return item is null ? NotFoundTodo(id) : Ok(item.ToDto());
    }

    /// <summary>Založí nový úkol.</summary>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Údaje nového úkolu.</param>
    /// <response code="201">Úkol byl vytvořen; hlavička <c>Location</c> odkazuje na nový zdroj.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo neprošlo validací.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPost]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<TodoItemDto>> Create(
        [FromBody] CreateTodoItemRequest request,
        CancellationToken cancellationToken)
    {
        var entity = request.ToEntity(_timeProvider.GetUtcNow());
        var created = await _repository.AddAsync(entity, cancellationToken);

        _logger.LogInformation(
            "Vytvořen úkol {TodoId} ({Title}) pro uživatele {UserId}.",
            created.Id, ForLog(created.Title), ForLog(created.UserId));

        return CreatedAtRoute(nameof(GetById), new { id = created.Id }, created.ToDto());
    }

    /// <summary>Založí úkol, který se opakuje každý týden.</summary>
    /// <remarks>
    /// Vznikne první výskyt a <c>repeatCount</c> dalších, každý o sedm dní později.
    /// Výskyty jsou samostatné úkoly: dokončení nebo smazání jednoho se ostatních nedotkne.
    /// Při chybě ve vstupu se nevytvoří žádný.
    /// </remarks>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Údaje opakovaného úkolu a počet opakování.</param>
    /// <response code="201">Výskyty byly vytvořeny, seřazené podle termínu; hlavička <c>Location</c> odkazuje na první z nich.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo neprošlo validací; nevznikl žádný úkol.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPost("repeat")]
    [ProducesResponseType(typeof(IReadOnlyList<TodoItemDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<IReadOnlyList<TodoItemDto>>> CreateRepeating(
        [FromBody] CreateRepeatingTodoItemRequest request,
        CancellationToken cancellationToken)
    {
        var entities = request.ToEntities(_timeProvider.GetUtcNow());
        var created = await _repository.AddRangeAsync(entities, cancellationToken);

        _logger.LogInformation(
            "Vytvořen opakovaný úkol ({Title}) pro uživatele {UserId} s {OccurrenceCount} výskyty od {FirstDueAtUtc}.",
            ForLog(created[0].Title), ForLog(created[0].UserId), created.Count, created[0].DueAtUtc);

        return CreatedAtRoute(
            nameof(GetById),
            new { id = created[0].Id },
            created.Select(item => item.ToDto()).ToList());
    }


    /// <summary>Přepíše existující úkol novými hodnotami.</summary>
    /// <remarks>
    /// Jde o úplnou aktualizaci: hodnota, která v těle chybí, se nastaví na výchozí
    /// (<c>description</c> a <c>dueAtUtc</c> na <c>null</c>, <c>priority</c> na <c>Normal</c>,
    /// <c>isCompleted</c> na <c>false</c>).
    /// Uživatel, kterému úkol patří (<c>userId</c>), se nemění.
    /// S polem <c>version</c> se změna uloží, jen pokud úkol mezitím nikdo jiný nezměnil;
    /// jinak vrátí <c>409 Conflict</c> a klient má úkol načíst znovu.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Nové hodnoty úkolu.</param>
    /// <response code="200">Aktualizovaný úkol.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo neprošlo validací.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="409">Úkol mezitím změnil jiný požadavek; <c>version</c> neodpovídá uložené verzi.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<TodoItemDto>> Update(
        Guid id,
        [FromBody] UpdateTodoItemRequest request,
        CancellationToken cancellationToken)
    {
        var entity = await _repository.GetByIdAsync(id, cancellationToken);
        if (entity is null)
        {
            return NotFoundTodo(id);
        }

        if (request.Version is { } expectedVersion && expectedVersion != entity.Version)
        {
            return ConflictTodo(id, expectedVersion, entity.Version);
        }

        var updated = request.ApplyTo(entity, _timeProvider.GetUtcNow());

        return await SaveAsync(updated, cancellationToken);
    }

    /// <summary>Změní stav dokončení úkolu.</summary>
    /// <remarks>
    /// Částečná změna: mění se jen pole z těla požadavku, zatím jen <c>isCompleted</c>.
    /// <c>true</c> úkol dokončí, <c>false</c> ho znovu otevře a smaže <c>completedAtUtc</c>.
    /// Když už úkol v požadovaném stavu je, nic se neuloží: <c>version</c> i <c>completedAtUtc</c>
    /// zůstanou původní, takže opakovaný požadavek nezpůsobí ostatním klientům zbytečný konflikt verzí.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Pole, která se mají změnit.</param>
    /// <response code="200">Úkol po změně.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo v něm chybí <c>isCompleted</c>.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="409">Úkol mezi načtením a uložením změnil jiný požadavek; stačí to zkusit znovu.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<TodoItemDto>> Patch(
        Guid id,
        [FromBody] PatchTodoItemRequest request,
        CancellationToken cancellationToken)
    {
        // [Required] zaručí, že hodnota přišla; bez ní by požadavek skončil 400 už před akcí.
        var isCompleted = request.IsCompleted
            ?? throw new ArgumentException("Pole isCompleted chybí.", nameof(request));

        return await ChangeCompletionAsync(id, isCompleted, cancellationToken);
    }

    /// <summary>Označí úkol za dokončený.</summary>
    /// <remarks>
    /// Zastaralé: dělá totéž co <c>PATCH /api/todos/{id}</c> s tělem <c>{"isCompleted": true}</c>,
    /// které má sloveso v metodě HTTP, ne v adrese, a umí úkol i znovu otevřít. Zůstává kvůli stávajícím klientům.
    /// U už dokončeného úkolu se nic neuloží: <c>version</c> i <c>completedAtUtc</c> zůstanou původní.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <response code="200">Úkol po změně stavu.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="409">Úkol mezi načtením a uložením změnil jiný požadavek; stačí to zkusit znovu.</response>
    [HttpPost("{id:guid}/complete")]
    [DeprecatedOperation]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<ActionResult<TodoItemDto>> Complete(Guid id, CancellationToken cancellationToken) =>
        ChangeCompletionAsync(id, isCompleted: true, cancellationToken);

    /// <summary>Smaže úkol.</summary>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <response code="204">Úkol byl smazán.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (!await _repository.DeleteAsync(id, cancellationToken))
        {
            return NotFoundTodo(id);
        }

        _logger.LogInformation("Smazán úkol {TodoId}.", id);

        return NoContent();
    }

    /// <summary>
    /// Hodnota od klienta upravená pro zápis do logu: konce řádků se nahradí mezerou.
    /// Jinak by klient mohl v názvu nebo <c>userId</c> poslat "\n" a do textového logu
    /// tak podstrčit falešný řádek (log forging, CodeQL <c>cs/log-forging</c>).
    /// </summary>
    private static string? ForLog(string? value) =>
        value?.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    /// <summary>
    /// Dokončí úkol, nebo ho znovu otevře. Když už v požadovaném stavu je, vrátí ho beze změny
    /// a nic neuloží – verze se tak zvýší jen při skutečné změně.
    /// </summary>
    private async Task<ActionResult<TodoItemDto>> ChangeCompletionAsync(
        Guid id,
        bool isCompleted,
        CancellationToken cancellationToken)
    {
        var entity = await _repository.GetByIdAsync(id, cancellationToken);
        if (entity is null)
        {
            return NotFoundTodo(id);
        }

        if (entity.IsCompleted == isCompleted)
        {
            return Ok(entity.ToDto());
        }

        var now = _timeProvider.GetUtcNow();
        var changed = isCompleted ? entity.Complete(now) : entity.Reopen(now);

        return await SaveAsync(changed, cancellationToken);
    }

    /// <summary>
    /// Uloží změněný úkol. Úložiště porovná verzi a zápis atomicky: když úkol mezi načtením
    /// a uložením změnil jiný požadavek (nebo jiná instance API), vrátí se 409 místo tichého přepsání.
    /// Odpověď 200 se sestaví z úkolu, který vrátilo úložiště – jen ten nese novou verzi.
    /// </summary>
    private async Task<ActionResult<TodoItemDto>> SaveAsync(TodoItem entity, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await _repository.UpdateAsync(entity, cancellationToken);

            return saved is not null
                ? Ok(saved.ToDto())
                : NotFoundTodo(entity.Id);
        }
        catch (TodoConcurrencyException exception)
        {
            return ConflictTodo(entity.Id, exception.ExpectedVersion, exception.ActualVersion);
        }
    }

    /// <summary>Jednotná odpověď 409 ve formátu ProblemDetails.</summary>
    private ObjectResult ConflictTodo(Guid id, int expectedVersion, int actualVersion) => Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Úkol se mezitím změnil",
        detail: $"Úkol s identifikátorem {id} má verzi {actualVersion}, změna vycházela z verze {expectedVersion}. "
              + "Načtěte úkol znovu a změnu zopakujte.");

    /// <summary>Jednotná odpověď 404 ve formátu ProblemDetails.</summary>
    private ObjectResult NotFoundTodo(Guid id) => Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Úkol nenalezen",
        detail: $"Úkol s identifikátorem {id} neexistuje.");
}

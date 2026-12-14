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
    /// <response code="200">Nalezený úkol; hlavička <c>ETag</c> nese jeho verzi.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    [HttpGet("{id:guid}", Name = nameof(GetById))]
    [ReturnsETag]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TodoItemDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _repository.GetByIdAsync(id, cancellationToken);

        return item is null ? NotFoundTodo(id) : OkWithETag(item);
    }

    /// <summary>Založí nový úkol.</summary>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Údaje nového úkolu.</param>
    /// <response code="201">Úkol byl vytvořen; hlavička <c>Location</c> odkazuje na nový zdroj, <c>ETag</c> nese jeho verzi.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo neprošlo validací.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPost]
    [ReturnsETag]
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

        Response.Headers.ETag = TodoETag.For(created.Version);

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
    /// Změna se uloží, jen pokud úkol mezitím nikdo jiný nezměnil, když klient pošle hlavičku
    /// <c>If-Match</c> s načteným <c>ETag</c> (jinak <c>412 Precondition Failed</c>), nebo pole <c>version</c>
    /// (jinak <c>409 Conflict</c>). V obou případech má klient úkol načíst znovu.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Nové hodnoty úkolu.</param>
    /// <response code="200">Aktualizovaný úkol; hlavička <c>ETag</c> nese jeho novou verzi.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo neprošlo validací, nebo si hlavička <c>If-Match</c> a pole <c>version</c> odporují.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="409">Úkol mezitím změnil jiný požadavek; <c>version</c> neodpovídá uložené verzi.</response>
    /// <response code="412">Úkol mezitím změnil jiný požadavek nebo neexistuje; hlavička <c>If-Match</c> neodpovídá uložené verzi.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPut("{id:guid}")]
    [ReturnsETag]
    [AcceptsIfMatch]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<TodoItemDto>> Update(
        Guid id,
        [FromBody] UpdateTodoItemRequest request,
        CancellationToken cancellationToken)
    {
        var ifMatch = Request.Headers.IfMatch;
        var ifMatchSent = ifMatch.Count > 0;

        if (ifMatchSent && request.Version is { } bodyVersion && !TodoETag.Matches(ifMatch, bodyVersion))
        {
            return ConflictingPreconditions();
        }

        var entity = await _repository.GetByIdAsync(id, cancellationToken);
        if (ifMatchSent && (entity is null || !TodoETag.Matches(ifMatch, entity.Version)))
        {
            return PreconditionFailedTodo(id, entity?.Version);
        }

        if (entity is null)
        {
            return NotFoundTodo(id);
        }

        if (request.Version is { } expectedVersion && expectedVersion != entity.Version)
        {
            return ConflictTodo(id, expectedVersion, entity.Version);
        }

        var updated = request.ApplyTo(entity, _timeProvider.GetUtcNow());

        return await SaveAsync(updated, ifMatchSent, cancellationToken);
    }

    /// <summary>Změní stav dokončení úkolu.</summary>
    /// <remarks>
    /// Částečná změna: mění se jen pole z těla požadavku, zatím jen <c>isCompleted</c>.
    /// <c>true</c> úkol dokončí, <c>false</c> ho znovu otevře a smaže <c>completedAtUtc</c>.
    /// Když už úkol v požadovaném stavu je, nic se neuloží: <c>version</c> i <c>completedAtUtc</c>
    /// zůstanou původní, takže opakovaný požadavek nezpůsobí ostatním klientům zbytečný konflikt verzí.
    /// S hlavičkou <c>If-Match</c> se změna provede, jen pokud úkol má verzi z načteného <c>ETag</c>.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <param name="request">Pole, která se mají změnit.</param>
    /// <response code="200">Úkol po změně; hlavička <c>ETag</c> nese jeho verzi.</response>
    /// <response code="400">Tělo požadavku není platný JSON nebo v něm chybí <c>isCompleted</c>.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="409">Úkol mezi načtením a uložením změnil jiný požadavek; stačí to zkusit znovu.</response>
    /// <response code="412">Úkol mezitím změnil jiný požadavek nebo neexistuje; hlavička <c>If-Match</c> neodpovídá uložené verzi.</response>
    /// <response code="415">Tělo požadavku není ve formátu JSON (chybí hlavička <c>Content-Type: application/json</c>).</response>
    [HttpPatch("{id:guid}")]
    [ReturnsETag]
    [AcceptsIfMatch]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    public async Task<ActionResult<TodoItemDto>> Patch(
        Guid id,
        [FromBody] PatchTodoItemRequest request,
        CancellationToken cancellationToken)
    {
        // [Required] zaručí, že hodnota přišla; bez ní by požadavek skončil 400 už před akcí.
        var isCompleted = request.IsCompleted
            ?? throw new ArgumentException("Pole isCompleted chybí.", nameof(request));

        return await ChangeCompletionAsync(id, isCompleted, honorIfMatch: true, cancellationToken);
    }

    /// <summary>Označí úkol za dokončený.</summary>
    /// <remarks>
    /// Zastaralé: dělá totéž co <c>PATCH /api/todos/{id}</c> s tělem <c>{"isCompleted": true}</c>,
    /// které má sloveso v metodě HTTP, ne v adrese, a umí úkol i znovu otevřít. Zůstává kvůli stávajícím klientům.
    /// U už dokončeného úkolu se nic neuloží: <c>version</c> i <c>completedAtUtc</c> zůstanou původní.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <response code="200">Úkol po změně stavu; hlavička <c>ETag</c> nese jeho verzi.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="409">Úkol mezi načtením a uložením změnil jiný požadavek; stačí to zkusit znovu.</response>
    [HttpPost("{id:guid}/complete")]
    [DeprecatedOperation]
    [ReturnsETag]
    [ProducesResponseType(typeof(TodoItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<ActionResult<TodoItemDto>> Complete(Guid id, CancellationToken cancellationToken) =>
        ChangeCompletionAsync(id, isCompleted: true, honorIfMatch: false, cancellationToken);

    /// <summary>Smaže úkol.</summary>
    /// <remarks>
    /// S hlavičkou <c>If-Match</c> se úkol smaže, jen pokud má verzi z načteného <c>ETag</c>;
    /// úkol, který mezitím změnil někdo jiný, tak nikdo nesmaže omylem.
    /// </remarks>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    /// <response code="204">Úkol byl smazán.</response>
    /// <response code="404">Úkol se zadaným identifikátorem neexistuje.</response>
    /// <response code="412">Úkol mezitím změnil jiný požadavek nebo neexistuje; hlavička <c>If-Match</c> neodpovídá uložené verzi.</response>
    [HttpDelete("{id:guid}")]
    [AcceptsIfMatch]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var ifMatch = Request.Headers.IfMatch;

        if (ifMatch.Count == 0)
        {
            if (!await _repository.DeleteAsync(id, cancellationToken: cancellationToken))
            {
                return NotFoundTodo(id);
            }
        }
        else
        {
            var entity = await _repository.GetByIdAsync(id, cancellationToken);
            if (entity is null || !TodoETag.Matches(ifMatch, entity.Version))
            {
                return PreconditionFailedTodo(id, entity?.Version);
            }

            try
            {
                // Úložiště porovná verzi a smaže atomicky: úkol změněný po vyhodnocení If-Match zůstane.
                if (!await _repository.DeleteAsync(id, entity.Version, cancellationToken))
                {
                    return PreconditionFailedTodo(id, actualVersion: null);
                }
            }
            catch (TodoConcurrencyException exception)
            {
                return PreconditionFailedTodo(id, exception.ActualVersion);
            }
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
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="isCompleted">Požadovaný stav dokončení.</param>
    /// <param name="honorIfMatch">Zda vyhodnotit hlavičku <c>If-Match</c>; zastaralé <c>/complete</c> ji nečte.</param>
    /// <param name="cancellationToken">Token pro zrušení operace.</param>
    private async Task<ActionResult<TodoItemDto>> ChangeCompletionAsync(
        Guid id,
        bool isCompleted,
        bool honorIfMatch,
        CancellationToken cancellationToken)
    {
        var ifMatch = Request.Headers.IfMatch;
        var ifMatchSent = honorIfMatch && ifMatch.Count > 0;

        var entity = await _repository.GetByIdAsync(id, cancellationToken);
        if (ifMatchSent && (entity is null || !TodoETag.Matches(ifMatch, entity.Version)))
        {
            return PreconditionFailedTodo(id, entity?.Version);
        }

        if (entity is null)
        {
            return NotFoundTodo(id);
        }

        if (entity.IsCompleted == isCompleted)
        {
            return OkWithETag(entity);
        }

        var now = _timeProvider.GetUtcNow();
        var changed = isCompleted ? entity.Complete(now) : entity.Reopen(now);

        return await SaveAsync(changed, ifMatchSent, cancellationToken);
    }

    /// <summary>
    /// Uloží změněný úkol. Úložiště porovná verzi a zápis atomicky: když úkol mezi načtením
    /// a uložením změnil jiný požadavek (nebo jiná instance API), vrátí se 409 – nebo 412,
    /// pokud klient poslal <c>If-Match</c> – místo tichého přepsání.
    /// Odpověď 200 se sestaví z úkolu, který vrátilo úložiště – jen ten nese novou verzi.
    /// </summary>
    private async Task<ActionResult<TodoItemDto>> SaveAsync(TodoItem entity, bool ifMatchSent, CancellationToken cancellationToken)
    {
        try
        {
            var saved = await _repository.UpdateAsync(entity, cancellationToken);

            if (saved is not null)
            {
                return OkWithETag(saved);
            }

            return ifMatchSent ? PreconditionFailedTodo(entity.Id, actualVersion: null) : NotFoundTodo(entity.Id);
        }
        catch (TodoConcurrencyException exception)
        {
            return ifMatchSent
                ? PreconditionFailedTodo(entity.Id, exception.ActualVersion)
                : ConflictTodo(entity.Id, exception.ExpectedVersion, exception.ActualVersion);
        }
    }

    /// <summary>Odpověď 200 s úkolem a jeho <c>ETag</c>, který může klient poslat v <c>If-Match</c>.</summary>
    private OkObjectResult OkWithETag(TodoItem item)
    {
        Response.Headers.ETag = TodoETag.For(item.Version);

        return Ok(item.ToDto());
    }

    /// <summary>Odpověď 400, když hlavička <c>If-Match</c> nepřipouští verzi z pole <c>version</c>.</summary>
    private ActionResult ConflictingPreconditions()
    {
        ModelState.AddModelError(
            "If-Match",
            "Hlavička If-Match a pole version si odporují. Pošlete jen jedno z nich, nebo obě se stejnou verzí.");

        // Kód 400 je uvedený výslovně. Bez ProblemDetailsFactory, například v jednotkovém testu
        // kontroleru, by ValidationProblem vrátil odpověď bez stavového kódu.
        return ValidationProblem(
            statusCode: StatusCodes.Status400BadRequest,
            modelStateDictionary: ModelState);
    }

    /// <summary>Jednotná odpověď 412: hlavička <c>If-Match</c> nepřipouští aktuální stav úkolu.</summary>
    private ObjectResult PreconditionFailedTodo(Guid id, int? actualVersion) => Problem(
        statusCode: StatusCodes.Status412PreconditionFailed,
        title: "Úkol se mezitím změnil",
        detail: actualVersion is { } version
            ? $"Úkol s identifikátorem {id} má ETag {TodoETag.For(version)}, hlavička If-Match ho nepřipouští. "
              + "Načtěte úkol znovu a změnu zopakujte."
            : $"Úkol s identifikátorem {id} neexistuje, hlavička If-Match proto nemůže platit.");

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

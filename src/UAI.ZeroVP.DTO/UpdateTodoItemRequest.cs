using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using UAI.ZeroVP.DTO.Json;

namespace UAI.ZeroVP.DTO;

/// <summary>
/// Vstup pro úplnou aktualizaci úkolu (HTTP PUT /api/todos/{id}).
/// Jde o "full update" – neposlané hodnoty se přepíší výchozími.
/// Uživatel, kterému úkol patří, se změnit nedá; pole <c>userId</c> se v těle ignoruje.
/// </summary>
public sealed record UpdateTodoItemRequest
{
    /// <summary>Krátký název úkolu. Povinný, 1–200 znaků.</summary>
    /// <remarks>
    /// Bez klíčového slova <c>required</c> ze stejného důvodu jako
    /// u <see cref="CreateTodoItemRequest.Title"/>.
    /// </remarks>
    /// <example>Napsat Dockerfile</example>
    [Required(AllowEmptyStrings = false, ErrorMessage = "Název úkolu je povinný.")]
    [StringLength(TodoLimits.TitleMaxLength, MinimumLength = 1, ErrorMessage = "Název musí mít {2} až {1} znaků.")]
    public string Title { get; init; } = string.Empty;

    /// <summary>Volitelný popis, maximálně 1000 znaků.</summary>
    /// <example>Vícefázový build, výsledný image do 400 MB.</example>
    [StringLength(TodoLimits.DescriptionMaxLength, ErrorMessage = "Popis smí mít nejvýše {1} znaků.")]
    public string? Description { get; init; }

    /// <summary>Priorita úkolu. Výchozí hodnota je <c>Normal</c>.</summary>
    [DefaultValue(TodoPriority.Normal)]
    [EnumDataType(typeof(TodoPriority), ErrorMessage = "Neplatná hodnota priority.")]
    public TodoPriority Priority { get; init; } = TodoPriority.Normal;

    /// <summary>Příznak dokončení úkolu. Výchozí hodnota je <c>false</c>.</summary>
    [DefaultValue(false)]
    public bool IsCompleted { get; init; }

    /// <summary>
    /// Termín splnění ve formátu ISO 8601. Hodnota bez časové zóny se bere jako UTC.
    /// Jde o úplnou aktualizaci: vynechání nebo <c>null</c> termín smaže.
    /// </summary>
    /// <example>2026-10-26T09:00:00Z</example>
    [JsonConverter(typeof(AssumeUtcDateTimeOffsetConverter))]
    public DateTimeOffset? DueAtUtc { get; init; }

    /// <summary>
    /// Verze úkolu, kterou klient naposledy načetl (pole <c>version</c> v odpovědi).
    /// Když se neshoduje s uloženou verzí, úkol mezitím změnil někdo jiný a API vrátí
    /// <c>409 Conflict</c> místo toho, aby jeho změnu přepsalo. Vynechání = bez kontroly.
    /// </summary>
    /// <example>3</example>
    [Range(0, int.MaxValue, ErrorMessage = "Verze nesmí být záporná.")]
    public int? Version { get; init; }
}

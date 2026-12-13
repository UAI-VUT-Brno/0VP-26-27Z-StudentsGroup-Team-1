using System.ComponentModel.DataAnnotations;

namespace UAI.ZeroVP.DTO;

/// <summary>
/// Vstup pro částečnou změnu úkolu (HTTP PATCH /api/todos/{id}).
/// Na rozdíl od <see cref="UpdateTodoItemRequest"/> mění jen pole, která obsahuje;
/// zatím jde jen o stav dokončení. Ostatní pole se mění úplnou aktualizací přes PUT.
/// </summary>
public sealed record PatchTodoItemRequest
{
    /// <summary>
    /// <c>true</c> úkol dokončí, <c>false</c> ho znovu otevře a smaže čas dokončení. Povinné.
    /// </summary>
    /// <example>true</example>
    [Required(ErrorMessage = "Pole isCompleted je povinné.")]
    public bool? IsCompleted { get; init; }
}

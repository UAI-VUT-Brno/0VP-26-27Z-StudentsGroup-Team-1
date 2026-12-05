namespace UAI.ZeroVP.Data.Abstractions;

/// <summary>
/// Úkol se mezi načtením a uložením změnil: uložená verze už neodpovídá verzi,
/// ze které volající vycházel. API ji převádí na odpověď <c>409 Conflict</c>.
/// </summary>
public sealed class TodoConcurrencyException : Exception
{
    /// <summary>Vytvoří výjimku pro úkol a obě verze.</summary>
    /// <param name="id">Identifikátor úkolu.</param>
    /// <param name="expectedVersion">Verze, ze které volající vycházel.</param>
    /// <param name="actualVersion">Verze, která je právě uložená.</param>
    public TodoConcurrencyException(Guid id, int expectedVersion, int actualVersion)
        : base($"Úkol {id} má verzi {actualVersion}, změna vycházela z verze {expectedVersion}.")
    {
        Id = id;
        ExpectedVersion = expectedVersion;
        ActualVersion = actualVersion;
    }

    /// <summary>Identifikátor úkolu.</summary>
    public Guid Id { get; }

    /// <summary>Verze, ze které volající vycházel.</summary>
    public int ExpectedVersion { get; }

    /// <summary>Verze, která je právě uložená.</summary>
    public int ActualVersion { get; }
}

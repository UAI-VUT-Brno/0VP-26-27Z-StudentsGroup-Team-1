namespace UAI.ZeroVP.DTO;

/// <summary>
/// Délkové limity polí úkolu na jednom místě. Sdílí je všechny požadavky, aby se pravidla
/// pro založení, opakovaný úkol a aktualizaci nemohla rozejít.
/// </summary>
public static class TodoLimits
{
    /// <summary>Největší povolená délka identifikátoru uživatele.</summary>
    public const int UserIdMaxLength = 100;

    /// <summary>Největší povolená délka názvu úkolu.</summary>
    public const int TitleMaxLength = 200;

    /// <summary>Největší povolená délka popisu úkolu.</summary>
    public const int DescriptionMaxLength = 1000;
}

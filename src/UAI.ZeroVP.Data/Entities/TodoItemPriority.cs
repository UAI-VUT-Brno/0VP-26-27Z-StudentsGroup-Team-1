namespace UAI.ZeroVP.Data.Entities;

/// <summary>
/// Priorita úkolu v datové vrstvě. Datová vrstva nezná kontrakt API, proto má vlastní výčet;
/// na prioritu v API ho převádí mapování v API vrstvě.
/// <para>
/// Názvy hodnot se ukládají do <c>todos.json</c> jako text, takže je nelze přejmenovat
/// bez převodu existujících souborů.
/// </para>
/// </summary>
public enum TodoItemPriority
{
    /// <summary>Nízká priorita.</summary>
    Low = 0,

    /// <summary>Běžná priorita (výchozí).</summary>
    Normal = 1,

    /// <summary>Vysoká priorita.</summary>
    High = 2
}

namespace UAI.ZeroVP.API.RateLimiting;

/// <summary>
/// Nastavení omezení počtu požadavků (sekce <c>RateLimiting</c> v <c>appsettings.json</c>,
/// v kontejneru např. <c>RateLimiting__PermitLimit=600</c>).
/// <para>
/// Každá klientská IP adresa smí v jednom časovém okně poslat nejvýše <see cref="PermitLimit"/>
/// požadavků; další dostane <c>429 Too Many Requests</c>. Limit platí pro každou instanci API zvlášť.
/// Za reverzní proxy vidí API adresu proxy, takže limit pak sdílejí všichni klienti.
/// </para>
/// </summary>
public sealed class RateLimitingOptions
{
    /// <summary>Název sekce v <c>appsettings.json</c>.</summary>
    public const string SectionName = "RateLimiting";

    /// <summary>Zapnout omezení. Vypnuté se hodí např. pro zátěžové testy.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Kolik požadavků smí jedna IP adresa poslat v jednom okně.</summary>
    public int PermitLimit { get; set; } = 300;

    /// <summary>Délka okna v sekundách.</summary>
    public int WindowSeconds { get; set; } = 10;
}

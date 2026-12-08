namespace UAI.ZeroVP.API.Health;

/// <summary>
/// Cesta endpointu pro kontrolu zdraví na jednom místě. Používá ji mapování endpointu,
/// výjimka z omezení počtu požadavků, úroveň logování i dokument OpenAPI – kdyby se
/// cesta změnila jen na jednom z nich, ostatní by tiše přestaly fungovat.
/// </summary>
public static class HealthEndpoint
{
    /// <summary>Cesta endpointu, na který se ptá HEALTHCHECK v Dockerfile.</summary>
    public const string Path = "/health";
}

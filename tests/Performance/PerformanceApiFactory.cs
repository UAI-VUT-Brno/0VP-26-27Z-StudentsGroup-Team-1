using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace UAI.ZeroVP.Tests.Performance;

/// <summary>
/// API pro zátěžové testy. Jeden běh testů zapíše přes 8 000 řádků logu, proto se logy
/// neukládají do <c>src/UAI.ZeroVP.API/logs/</c>, ale do dočasné složky systému.
/// <para>
/// Úkoly se ukládají do souboru JSON stejně jako ve výchozím nastavení aplikace a v kontejneru.
/// Měří se tak skutečné úložiště se zámkem a zápisem celého souboru, ne paměť. Každá továrna
/// má vlastní soubor v dočasné složce, který se po testech smaže.
/// </para>
/// <para>
/// Omezení počtu požadavků je vypnuté: zátěžový test posílá z jedné adresy záměrně víc
/// požadavků, než limit pro běžného klienta povoluje.
/// </para>
/// </summary>
public sealed class PerformanceApiFactory : WebApplicationFactory<Program>
{
    /// <summary>Složka s logy zátěžových testů, např. <c>%TEMP%\uai-zerovp-performance-tests</c>.</summary>
    public static readonly string LogDirectory = Path.Combine(Path.GetTempPath(), "uai-zerovp-performance-tests");

    private readonly string _dataDirectory =
        Path.Combine(Path.GetTempPath(), "uai-zerovp-performance-data", Guid.NewGuid().ToString("N"));

    /// <summary>Soubor s úkoly, nad kterým zátěžový test běží.</summary>
    public string TodoFilePath => Path.Combine(_dataDirectory, "todos.json");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("PersistentLogging:FilePath", Path.Combine(LogDirectory, "uai-zerovp-.log"));
        builder.UseSetting("Todo:Storage:FilePath", TodoFilePath);
        builder.UseSetting("RateLimiting:Enabled", "false");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing && Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}

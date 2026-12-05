using Microsoft.Extensions.Diagnostics.HealthChecks;
using UAI.ZeroVP.Data.Abstractions;

namespace UAI.ZeroVP.API.Health;

/// <summary>
/// Ověří, že úložiště úkolů odpovídá. U souboru JSON tím projde celá cesta jednoho čtení:
/// zamčení souboru <c>.lock</c>, přečtení a rozparsování <c>todos.json</c>.
/// <para>
/// Bez této kontroly by <c>/health</c> hlásil "Healthy", i když API kvůli nedostupnému
/// svazku nebo zámku drženému jinou instancí vrací na každý požadavek chybu 500.
/// </para>
/// </summary>
public sealed class TodoStorageHealthCheck : IHealthCheck
{
    /// <summary>Název kontroly v registraci health checks.</summary>
    public const string Name = "todo-storage";

    private readonly ITodoRepository _repository;
    private readonly ILogger<TodoStorageHealthCheck> _logger;

    /// <summary>Vytvoří kontrolu nad úložištěm z DI kontejneru.</summary>
    public TodoStorageHealthCheck(ITodoRepository repository, ILogger<TodoStorageHealthCheck> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var count = await _repository.CountAsync(cancellationToken);

            return HealthCheckResult.Healthy($"Úložiště odpovídá, obsahuje {count} úkolů.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Podrobnosti jen do logu: /health je veřejný a cesty k souborům do odpovědi nepatří.
            _logger.LogError(exception, "Kontrola zdraví úložiště úkolů selhala.");

            return new HealthCheckResult(context.Registration.FailureStatus, "Úložiště úkolů nefunguje.");
        }
    }
}

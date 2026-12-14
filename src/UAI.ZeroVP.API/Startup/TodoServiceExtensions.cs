using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.OpenApi;
using Serilog;
using Serilog.Events;
using UAI.ZeroVP.API.Health;
using UAI.ZeroVP.API.Instance;
using UAI.ZeroVP.API.OpenApi;
using UAI.ZeroVP.API.RateLimiting;
using UAI.ZeroVP.Data.DependencyInjection;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.JsonFile;

namespace UAI.ZeroVP.API.Startup;

/// <summary>
/// Registrace služeb aplikace rozdělené do pojmenovaných kroků, aby <c>Program.cs</c> četl
/// jako seznam toho, co aplikace potřebuje, a každý krok šlo najít a změnit samostatně.
/// </summary>
public static class TodoServiceExtensions
{
    /// <summary>
    /// Nastaví Serilog: zápis do konzole a do denně rotovaného souboru, v každém řádku jméno instance.
    /// Cestu k souboru čte z <c>PersistentLogging:FilePath</c>; relativní cesta se počítá od kořene aplikace.
    /// </summary>
    /// <param name="builder">Builder aplikace, ze kterého se čte nastavení a kořen aplikace.</param>
    /// <param name="instance">Jméno této instance, které se připíše ke každému řádku logu.</param>
    public static WebApplicationBuilder AddTodoLogging(this WebApplicationBuilder builder, InstanceIdentity instance)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(instance);

        var configuredLogFilePath =
            builder.Configuration["PersistentLogging:FilePath"]
            ?? "logs/uai-zerovp-.log";

        var logFilePath = Path.IsPathRooted(configuredLogFilePath)
            ? configuredLogFilePath
            : Path.Combine(builder.Environment.ContentRootPath, configuredLogFilePath);

        builder.Services.AddSerilog((services, loggerConfiguration) =>
        {
            loggerConfiguration
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                // Jméno instance v každém řádku logu.
                .Enrich.WithProperty("InstanceName", instance.Name)
                // Zápis do konzole a souboru běží na pozadí – požadavek nečeká na disk ani na terminál.
                .WriteTo.Async(sinks =>
                {
                    sinks.Console(
                        outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{InstanceName}] {Message:lj}{NewLine}{Exception}");
                    sinks.File(
                        logFilePath,
                        rollingInterval: RollingInterval.Day,
                        shared: true,
                        outputTemplate:
                            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{InstanceName}] [{SourceContext}] {Message:lj}{NewLine}{Exception}");

                });
        });

        return builder;
    }

    /// <summary>
    /// Zaregistruje datovou vrstvu. Nastavení ukázkových dat se čte ze sekce "Todo",
    /// v kontejneru ho lze přepsat proměnnou prostředí Todo__SeedSampleData.
    /// S vyplněnou cestou Todo:Storage:FilePath se úkoly čtou a ukládají do souboru JSON při každé
    /// operaci, takže ho může sdílet víc instancí API; prázdná cesta = data jen v paměti (např. v testech).
    /// </summary>
    /// <param name="builder">Builder aplikace, ze kterého se čte nastavení a kořen aplikace.</param>
    public static WebApplicationBuilder AddTodoStorage(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var configuredTodoFilePath = builder.Configuration[$"{JsonFileTodoOptions.SectionName}:FilePath"];

        if (string.IsNullOrWhiteSpace(configuredTodoFilePath))
        {
            builder.Services.AddInMemoryTodoData(options =>
                builder.Configuration.GetSection(InMemoryTodoOptions.SectionName).Bind(options));
        }
        else
        {
            // Relativní cesta se počítá od kořene aplikace, stejně jako u logů.
            var todoFilePath = Path.IsPathRooted(configuredTodoFilePath)
                ? configuredTodoFilePath
                : Path.Combine(builder.Environment.ContentRootPath, configuredTodoFilePath);

            builder.Services.AddJsonFileTodoData(
                storage => storage.FilePath = todoFilePath,
                options => builder.Configuration.GetSection(InMemoryTodoOptions.SectionName).Bind(options));
        }

        return builder;
    }

    /// <summary>
    /// Omezí počet požadavků z jedné IP adresy – ochrana před zahlcením jedním klientem.
    /// Endpoint <c>/health</c> se neomezuje a odmítnutý požadavek dostane 429 jako ProblemDetails.
    /// </summary>
    /// <param name="services">Kolekce služeb aplikace.</param>
    /// <param name="rateLimiting">Limit a délka okna načtené z nastavení.</param>
    public static IServiceCollection AddTodoRateLimiting(this IServiceCollection services, RateLimitingOptions rateLimiting)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(rateLimiting);

        if (!rateLimiting.Enabled)
        {
            return services;
        }

        if (rateLimiting.PermitLimit <= 0 || rateLimiting.WindowSeconds <= 0)
        {
            throw new InvalidOperationException(
                "RateLimiting:PermitLimit a RateLimiting:WindowSeconds musí být kladná celá čísla, pokud je RateLimiting:Enabled=true.");
        }

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                // /health se neomezuje: HEALTHCHECK Dockeru nesmí kontejner shodit kvůli limitu.
                context.Request.Path.StartsWithSegments(HealthEndpoint.Path)
                    ? RateLimitPartition.GetNoLimiter("health")
                    : RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = rateLimiting.PermitLimit,
                            Window = TimeSpan.FromSeconds(rateLimiting.WindowSeconds),
                            QueueLimit = 0
                        }));

            // Odpověď 429 ve stejném formátu ProblemDetails jako ostatní chyby, s hlavičkou Retry-After.
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var problemDetails = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problemDetails.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails =
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Příliš mnoho požadavků",
                        Detail = "Limit počtu požadavků byl překročen. Zkuste to znovu později."
                    }
                });
            };
        });

        return services;
    }

    /// <summary>
    /// Popis API ve formátu OpenAPI. Dokument generuje vestavěná knihovna .NET 10
    /// (Microsoft.AspNetCore.OpenApi) a vystavuje ho na /openapi/v1.json.
    /// Swagger UI je pak jen prohlížeč tohoto dokumentu – žádný druhý generátor.
    /// </summary>
    /// <param name="services">Kolekce služeb aplikace.</param>
    public static IServiceCollection AddTodoOpenApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, context, cancellationToken) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "UAI.ZeroVP – ToDo API",
                    Version = "v1",
                    Description = "Ukázkové API pro výuku Dockeru. Úkoly ukládá do souboru JSON, "
                                + "který může sdílet několik běžících instancí API."
                };

                return Task.CompletedTask;
            });

            // Co generátor z kódu nevyčte: endpoint /health, hlavička Location, odpovědi bez těla,
            // typ data s vlastním převodníkem JSON.
            options.AddDocumentTransformer<HealthCheckDocumentTransformer>();
            options.AddOperationTransformer<ResponsesOperationTransformer>();
            options.AddOperationTransformer<DeprecatedOperationTransformer>();
            options.AddOperationTransformer<ConditionalRequestsOperationTransformer>();
            options.AddSchemaTransformer<AssumeUtcDateTimeSchemaTransformer>();
        });

        return services;
    }
}

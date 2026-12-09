using Serilog;
using Serilog.Events;
using UAI.ZeroVP.API.Health;
using UAI.ZeroVP.API.Instance;

namespace UAI.ZeroVP.API.Startup;

/// <summary>
/// Sestavení HTTP pipeline na jednom místě. Na pořadí middleware záleží (např. hlavička
/// X-Instance-Id musí být před obsluhou výjimek, limit požadavků až za logováním),
/// proto je celé v jedné metodě a dá se přečíst odshora dolů.
/// </summary>
public static class TodoPipelineExtensions
{
    /// <summary>
    /// Zapojí middleware a endpointy v pevném pořadí: X-Instance-Id, obsluha výjimek, stavové stránky,
    /// logování požadavků, limit požadavků, OpenAPI a Swagger UI, <c>/health</c>, kontrolery, MCP
    /// a přesměrování z kořene.
    /// </summary>
    /// <param name="app">Sestavená aplikace.</param>
    /// <param name="rateLimitingEnabled">
    /// Zda je zapnuté omezení počtu požadavků. Musí odpovídat registraci služeb,
    /// jinak by <c>UseRateLimiter</c> neměl své služby.
    /// </param>
    /// <param name="mcpEnabled">
    /// Zda je zapnutý server MCP. Musí odpovídat registraci služeb, jinak by <c>MapMcp</c> neměl své služby.
    /// </param>
    public static WebApplication UseTodoPipeline(this WebApplication app, bool rateLimitingEnabled, bool mcpEnabled)
    {
        ArgumentNullException.ThrowIfNull(app);

        var instance = app.Services.GetRequiredService<InstanceIdentity>();

        // Limit doby odezvy API. Pomalejší požadavky se v logu zvýrazní jako Warning.
        var responseTimeBudgetMs = app.Configuration.GetValue("Performance:ResponseTimeBudgetMs", 500.0);

        // Swagger UI je ve vývoji zapnutý; v kontejneru (prostředí Production) se dá
        // zapnout proměnnou prostředí Swagger__Enabled=true.
        var swaggerEnabled = app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment());

        // Každá odpověď nese jméno instance v hlavičce X-Instance-Id. Nastavuje se až těsně před
        // odesláním (OnStarting), protože obsluha výjimek hlavičky odpovědi maže – i chyba 500
        // tak ukáže, která instance selhala.
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[InstanceIdentity.HeaderName] = instance.Name;
                return Task.CompletedTask;
            });

            return next(context);
        });

        // Bez přesměrování na HTTPS: kontejner vystavuje jen HTTP a docker-compose publikuje
        // porty pouze na 127.0.0.1, takže API není dostupné z jiných počítačů. Ostrý provoz
        // by před API potřeboval TLS (například reverzní proxy); ta ale není součástí projektu.
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        app.UseSerilogRequestLogging(options =>
        {
            options.GetLevel = (httpContext, elapsedMs, exception) =>
            {
                if (exception is not null || httpContext.Response.StatusCode >= 500)
                {
                    return LogEventLevel.Error;
                }

                if (httpContext.Response.StatusCode >= 400)
                {
                    return LogEventLevel.Warning;
                }

                // Úspěšný, ale pomalý požadavek – i zdravotní kontrola, pomalá /health je také problém.
                if (elapsedMs > responseTimeBudgetMs)
                {
                    return LogEventLevel.Warning;
                }

                if (httpContext.Request.Path.StartsWithSegments(HealthEndpoint.Path))
                {
                    return LogEventLevel.Verbose;
                }

                return LogEventLevel.Information;
            };
        });

        // Až za logováním požadavků, aby se odmítnuté požadavky (429) v logu objevily jako Warning.
        if (rateLimitingEnabled)
        {
            app.UseRateLimiter();
        }

        if (swaggerEnabled)
        {
            // Strojově čitelný popis API: /openapi/v1.json a stejný dokument ve formátu YAML.
            app.MapOpenApi();
            app.MapOpenApi("/openapi/{documentName}.yaml");

            // Interaktivní dokumentace nad tímto popisem – http://localhost:5258/swagger
            app.UseSwaggerUI(options =>
            {
                options.SwaggerEndpoint("/openapi/v1.json", "UAI.ZeroVP – ToDo API v1");
                options.RoutePrefix = "swagger";
                options.DocumentTitle = "UAI.ZeroVP – ToDo API";

                // Formulář pro odeslání požadavku je otevřený hned, bez klikání na "Try it out".
                options.EnableTryItOutByDefault();
            });
        }

        app.MapHealthChecks(HealthEndpoint.Path);
        app.MapControllers();

        if (mcpEnabled)
        {
            app.MapMcp("/mcp").ExcludeFromDescription();
        }

        // Kořen vede na Swagger, ať má "docker run" hned co ukázat.
        // Když je Swagger vypnutý, přesměruje rovnou na seznam úkolů.
        app.MapGet("/", () => Results.Redirect(swaggerEnabled ? "/swagger" : "/api/todos"))
           .ExcludeFromDescription();

        return app;
    }
}

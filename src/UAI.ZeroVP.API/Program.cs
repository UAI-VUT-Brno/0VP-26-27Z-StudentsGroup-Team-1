using System.Text.Json;
using System.Text.Json.Serialization;
using UAI.ZeroVP.API.Health;
using UAI.ZeroVP.API.Instance;
using UAI.ZeroVP.API.Mcp;
using UAI.ZeroVP.API.RateLimiting;
using UAI.ZeroVP.API.Startup;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);

// Limit doby odezvy API. Pomalejší požadavky se v logu zvýrazní jako Warning.
var responseTimeBudgetMs = builder.Configuration.GetValue("Performance:ResponseTimeBudgetMs", 500.0);

// Jméno této instance – při běhu několika instancí podle něj poznáme, která co obsloužila.
var instance = InstanceIdentity.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(instance);

builder.AddTodoLogging(instance);

builder.Services.AddControllers()
    .AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions));

// Generátor OpenAPI nečte nastavení kontrolerů výše, ale nastavení minimal API.
// Bez tohoto řádku by dokument popisoval výčty jako čísla, i když je API posílá jako řetězce.
builder.Services.ConfigureHttpJsonOptions(options => ConfigureJson(options.SerializerOptions));

var mcpEnabled = builder.Configuration.GetValue("Mcp:Enabled", builder.Environment.IsDevelopment());
if (mcpEnabled)
{
    builder.Services.AddMcpServer()
        .WithHttpTransport()
        .WithTools<TodoTools>();
}

// Jednotné chybové odpovědi ve formátu ProblemDetails (RFC 9457).
builder.Services.AddProblemDetails();

// Zdroj času jako služba – kontrolery i repozitář si ho berou z DI.
builder.Services.AddSingleton(TimeProvider.System);

builder.AddTodoStorage();

// Kontrola zdraví aplikace pro HEALTHCHECK v Dockerfile. Ověřuje i úložiště úkolů:
// aplikace, která nedokáže přečíst todos.json, zdravá není. Časový limit je kratší
// než timeout HEALTHCHECK (5 s), aby /health stihl odpovědět "Unhealthy".
builder.Services.AddHealthChecks()
    .AddCheck<TodoStorageHealthCheck>(TodoStorageHealthCheck.Name, timeout: TimeSpan.FromSeconds(3));

// Omezení počtu požadavků z jedné IP adresy – ochrana před zahlcením jedním klientem.
var rateLimiting = builder.Configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>()
    ?? new RateLimitingOptions();

if (rateLimiting.Enabled)
{
    builder.Services.AddTodoRateLimiting(rateLimiting);
}

builder.Services.AddTodoOpenApi();

var app = builder.Build();

app.Lifetime.ApplicationStarted.Register(() =>
    app.Logger.LogInformation(
        "Application lifecycle event {Event} completed with result {Result}.",
        "Start",
        "Success"));

app.Lifetime.ApplicationStopped.Register(() =>
    app.Logger.LogInformation(
        "Application lifecycle event {Event} completed with result {Result}.",
        "Stop",
        "Success"));

// Swagger UI je ve vývoji zapnutý; v kontejneru (prostředí Production) se dá
// zapnout proměnnou prostředí Swagger__Enabled=true.
var swaggerEnabled = app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment());

// --- HTTP pipeline --------------------------------------------------------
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

// Bez přesměrování na HTTPS: v kontejneru se vystavuje pouze HTTP port
// a TLS řeší až reverzní proxy před ním.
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
if (rateLimiting.Enabled)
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

app.Run();

// Jedno nastavení JSON pro kontrolery i pro dokument OpenAPI, aby se nerozcházely.
static void ConfigureJson(JsonSerializerOptions options)
{
    // Výčty posílá API jako řetězce ("High"), ne jako čísla – čitelnější v curl i ve Swaggeru.
    options.Converters.Add(new JsonStringEnumConverter());

    // Čísla pouze jako JSON čísla. Výchozí webové nastavení přijímá i "5" v uvozovkách
    // a dokument by pak u každého čísla uváděl typ "integer nebo string".
    options.NumberHandling = JsonNumberHandling.Strict;
}


using System.Text.Json;
using System.Text.Json.Serialization;
using UAI.ZeroVP.API.Health;
using UAI.ZeroVP.API.Instance;
using UAI.ZeroVP.API.Mcp;
using UAI.ZeroVP.API.RateLimiting;
using UAI.ZeroVP.API.Startup;
using UAI.ZeroVP.Data.Abstractions;

var builder = WebApplication.CreateBuilder(args);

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

// Start of the task repository: create it now, so it loads the tasks from the file when the app
// starts, not when the first request comes. When the app stops, the DI container disposes it,
// and Dispose saves the tasks one last time.
app.Services.GetRequiredService<ITodoRepository>();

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

app.UseTodoPipeline(rateLimitingEnabled: rateLimiting.Enabled, mcpEnabled: mcpEnabled);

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


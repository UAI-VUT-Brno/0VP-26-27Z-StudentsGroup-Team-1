using System.Net;
using System.Text;
using System.Text.Json;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// Termín splnění (<c>dueAtUtc</c>) u běžného úkolu přes skutečné HTTP: dá se zadat při založení,
/// změnit a smazat úplnou aktualizací (<c>PUT</c>). Dřív termín nešel nastavit vůbec
/// a <c>PUT</c> ho tiše ponechával, ačkoli dokumentace slibovala úplnou aktualizaci.
/// </summary>
public sealed class TodoDueDateEndpointTests : IClassFixture<ApiTestFactory>
{
    private readonly HttpClient _client;

    public TodoDueDateEndpointTests(ApiTestFactory factory) => _client = factory.CreateClient();

    [Theory]
    [InlineData("2026-10-26T09:00:00Z", "2026-10-26T09:00:00+00:00")]
    [InlineData("2026-10-26T09:00:00", "2026-10-26T09:00:00+00:00")]
    [InlineData("2026-10-26T11:00:00+02:00", "2026-10-26T09:00:00+00:00")]
    public async Task Post_WithDueAtUtc_StoresItInUtc(string sent, string expected)
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos",
            JsonSerializer.Serialize(new { userId = "jan.novak", title = "S termínem", dueAtUtc = sent }));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(DateTimeOffset.Parse(expected), await ReadDueAtUtcAsync(created));

        using var detail = await _client.GetAsync(created.Headers.Location);
        Assert.Equal(DateTimeOffset.Parse(expected), await ReadDueAtUtcAsync(detail));
    }

    [Fact]
    public async Task Post_WithoutDueAtUtc_HasNoDueDate()
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Bez termínu"}""");

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Null(await ReadDueAtUtcAsync(created));
    }

    [Fact]
    public async Task Post_InvalidDueAtUtc_Returns400()
    {
        using var response = await SendJsonAsync(HttpMethod.Post, "/api/todos",
            """{"userId":"jan.novak","title":"Úkol","dueAtUtc":"zítra"}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Put_WithDueAtUtc_ChangesTheDueDate()
    {
        var url = await CreateAsync("""{"userId":"jan.novak","title":"Úkol","dueAtUtc":"2026-10-26T09:00:00Z"}""");

        using var updated = await SendJsonAsync(HttpMethod.Put, url, """{"title":"Úkol","dueAtUtc":"2026-11-02T09:00:00Z"}""");

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero), await ReadDueAtUtcAsync(updated));
    }

    [Theory]
    [InlineData("""{"title":"Úkol"}""")]
    [InlineData("""{"title":"Úkol","dueAtUtc":null}""")]
    public async Task Put_WithoutDueAtUtc_ClearsTheDueDate(string body)
    {
        // Úplná aktualizace: co v těle chybí, se nastaví na výchozí hodnotu, u termínu null.
        var url = await CreateAsync("""{"userId":"jan.novak","title":"Úkol","dueAtUtc":"2026-10-26T09:00:00Z"}""");

        using var updated = await SendJsonAsync(HttpMethod.Put, url, body);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Null(await ReadDueAtUtcAsync(updated));
    }

    private async Task<string> CreateAsync(string body)
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return created.Headers.Location!.ToString();
    }

    private Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string url, string body) =>
        _client.SendAsync(new HttpRequestMessage(method, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static async Task<DateTimeOffset?> ReadDueAtUtcAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var dueAtUtc = json.RootElement.GetProperty("dueAtUtc");
        return dueAtUtc.ValueKind == JsonValueKind.Null ? null : dueAtUtc.GetDateTimeOffset();
    }
}

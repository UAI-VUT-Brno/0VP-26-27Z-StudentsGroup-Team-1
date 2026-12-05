using System.Net;
using System.Text;
using System.Text.Json;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// Optimistic concurrency přes skutečné HTTP: každá změna zvýší <c>version</c> a <c>PUT</c>
/// se starou verzí skončí <c>409 Conflict</c>, místo aby tiše přepsal cizí změnu.
/// </summary>
public sealed class TodoConcurrencyEndpointTests : IClassFixture<ApiTestFactory>
{
    private readonly HttpClient _client;

    public TodoConcurrencyEndpointTests(ApiTestFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task NewTodo_HasVersionZero_AndEveryChangeIncrementsIt()
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");
        var url = created.Headers.Location!.ToString();
        Assert.Equal(0, await ReadVersionAsync(created));

        using var updated = await SendJsonAsync(HttpMethod.Put, url, """{"title":"Změna"}""");
        Assert.Equal(1, await ReadVersionAsync(updated));

        using var completed = await _client.PostAsync(url + "/complete", content: null);
        Assert.Equal(2, await ReadVersionAsync(completed));

        using var detail = await _client.GetAsync(url);
        Assert.Equal(2, await ReadVersionAsync(detail));
    }

    [Fact]
    public async Task Put_WithCurrentVersion_Succeeds()
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");
        var url = created.Headers.Location!.ToString();

        using var updated = await SendJsonAsync(HttpMethod.Put, url, """{"title":"Změna","version":0}""");

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(1, await ReadVersionAsync(updated));
    }

    [Fact]
    public async Task Put_WithStaleVersion_Returns409AndKeepsTheOtherChange()
    {
        // Dva klienti načetli verzi 0. První uloží změnu, druhý pak posílá svou změnu ze staré verze.
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");
        var url = created.Headers.Location!.ToString();
        using var first = await SendJsonAsync(HttpMethod.Put, url, """{"title":"Změna prvního klienta","version":0}""");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await SendJsonAsync(HttpMethod.Put, url, """{"title":"Změna druhého klienta","version":0}""");

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        using var problem = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal(409, problem.RootElement.GetProperty("status").GetInt32());

        using var detail = JsonDocument.Parse(await _client.GetStringAsync(url));
        Assert.Equal("Změna prvního klienta", detail.RootElement.GetProperty("title").GetString());
        Assert.Equal(1, detail.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Put_NegativeVersion_Returns400()
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");

        using var response = await SendJsonAsync(HttpMethod.Put, created.Headers.Location!.ToString(), """{"title":"Změna","version":-1}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string url, string body) =>
        _client.SendAsync(new HttpRequestMessage(method, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static async Task<int> ReadVersionAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("version").GetInt32();
    }
}

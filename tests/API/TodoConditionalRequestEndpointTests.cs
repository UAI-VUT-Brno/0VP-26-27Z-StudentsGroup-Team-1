using System.Net;
using System.Text;
using System.Text.Json;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// Podmíněné požadavky přes skutečné HTTP: odpověď s úkolem nese <c>ETag</c> s jeho verzí
/// a <c>PUT</c>, <c>PATCH</c> i <c>DELETE</c> s neplatnou hlavičkou <c>If-Match</c> skončí
/// <c>412 Precondition Failed</c>, místo aby změnily úkol, který mezitím změnil někdo jiný.
/// </summary>
public sealed class TodoConditionalRequestEndpointTests : IClassFixture<ApiTestFactory>
{
    private readonly HttpClient _client;

    public TodoConditionalRequestEndpointTests(ApiTestFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task PatchAndDelete_WithIfMatch_FollowTheETag()
    {
        // Stejný postup jako ruční kontrola v issue #78, jen proti jedné instanci.
        using var created = await SendAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("\"0\"", ReadETag(created));
        var url = created.Headers.Location!.ToString();

        using var completed = await SendAsync(HttpMethod.Patch, url, """{"isCompleted":true}""", ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal("\"1\"", ReadETag(completed));

        using var repeated = await SendAsync(HttpMethod.Patch, url, """{"isCompleted":true}""", ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, repeated.StatusCode);

        using var deleted = await SendAsync(HttpMethod.Delete, url, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task Get_ExistingTask_ReturnsETagWithItsVersion()
    {
        var url = await CreateTodoAsync();
        using var updated = await SendAsync(HttpMethod.Put, url, """{"title":"Změna"}""");
        Assert.Equal("\"1\"", ReadETag(updated));

        using var detail = await _client.GetAsync(url);

        Assert.Equal("\"1\"", ReadETag(detail));
        using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Put_IfMatchFromBeforeAnotherChange_Returns412AndKeepsTheOtherChange()
    {
        var url = await CreateTodoAsync();
        using var first = await SendAsync(HttpMethod.Put, url, """{"title":"Změna prvního klienta"}""", ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var second = await SendAsync(HttpMethod.Put, url, """{"title":"Změna druhého klienta"}""", ifMatch: "\"0\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, second.StatusCode);
        using var problem = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal(412, problem.RootElement.GetProperty("status").GetInt32());
        using var detail = JsonDocument.Parse(await _client.GetStringAsync(url));
        Assert.Equal("Změna prvního klienta", detail.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Put_WeakETagInIfMatch_Returns412()
    {
        var url = await CreateTodoAsync();

        using var response = await SendAsync(HttpMethod.Put, url, """{"title":"Změna"}""", ifMatch: "W/\"0\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    [Fact]
    public async Task Put_IfMatchAndContradictingVersion_Returns400()
    {
        var url = await CreateTodoAsync();

        using var response = await SendAsync(HttpMethod.Put, url, """{"title":"Změna","version":2}""", ifMatch: "\"0\"");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("If-Match", out _), json.RootElement.ToString());
    }

    [Fact]
    public async Task Delete_IfMatchFromBeforeAnotherChange_Returns412AndKeepsTheTask()
    {
        var url = await CreateTodoAsync();
        using var changed = await SendAsync(HttpMethod.Patch, url, """{"isCompleted":true}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        using var response = await SendAsync(HttpMethod.Delete, url, ifMatch: "\"0\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        using var detail = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
    }

    [Fact]
    public async Task Delete_IfMatchOnUnknownTask_Returns412()
    {
        using var response = await SendAsync(HttpMethod.Delete, $"/api/todos/{Guid.NewGuid()}", ifMatch: "*");

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    private async Task<string> CreateTodoAsync()
    {
        using var created = await SendAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        return created.Headers.Location!.ToString();
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? body = null, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (ifMatch is not null)
        {
            // Bez ověření formátu, aby šly poslat i slabé nebo neplatné hodnoty.
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return _client.SendAsync(request);
    }

    private static string ReadETag(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("ETag"));
}

using System.Net;
using System.Text;
using System.Text.Json;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// <c>PATCH /api/todos/{id}</c> přes skutečné HTTP: validace těla, typ obsahu a změna stavu dokončení.
/// </summary>
public sealed class TodoPatchEndpointTests : IClassFixture<ApiTestFactory>
{
    private readonly HttpClient _client;

    public TodoPatchEndpointTests(ApiTestFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task Patch_IsCompletedTrue_CompletesTaskAndIncrementsVersion()
    {
        var url = await CreateTodoAsync();

        using var response = await SendJsonAsync(HttpMethod.Patch, url, """{"isCompleted":true}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("isCompleted").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("completedAtUtc").ValueKind);
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Patch_IsCompletedFalse_ReopensCompletedTask()
    {
        var url = await CreateTodoAsync();
        using var completed = await SendJsonAsync(HttpMethod.Patch, url, """{"isCompleted":true}""");
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);

        using var reopened = await SendJsonAsync(HttpMethod.Patch, url, """{"isCompleted":false}""");

        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        using var json = JsonDocument.Parse(await reopened.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("isCompleted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("completedAtUtc").ValueKind);
        Assert.Equal(2, json.RootElement.GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"isCompleted":null}""")]
    public async Task Patch_MissingIsCompleted_Returns400AndChangesNothing(string body)
    {
        var url = await CreateTodoAsync();

        using var response = await SendJsonAsync(HttpMethod.Patch, url, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("IsCompleted", out _), json.RootElement.ToString());
        using var detail = JsonDocument.Parse(await _client.GetStringAsync(url));
        Assert.Equal(0, detail.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Patch_BodyNotJson_Returns415()
    {
        var url = await CreateTodoAsync();

        using var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent("isCompleted=true", Encoding.UTF8, "text/plain")
        });

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Patch_UnknownId_Returns404()
    {
        using var response = await SendJsonAsync(HttpMethod.Patch, $"/api/todos/{Guid.NewGuid()}", """{"isCompleted":true}""");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<string> CreateTodoAsync()
    {
        using var created = await SendJsonAsync(HttpMethod.Post, "/api/todos", """{"userId":"jan.novak","title":"Úkol"}""");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        return created.Headers.Location!.ToString();
    }

    private Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string url, string body) =>
        _client.SendAsync(new HttpRequestMessage(method, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
}

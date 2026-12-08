using System.Net;
using System.Text;
using System.Text.Json;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// Filtrování seznamu úkolů podle uživatele a stavu dokončení přes skutečné HTTP.
/// </summary>
/// <remarks>
/// Každý test dostane vlastní API s prázdným úložištěm (xUnit vytváří instanci třídy pro každý test),
/// takže úkoly z jednoho testu neovlivní výsledek filtru v jiném.
/// </remarks>
public sealed class TodoUserFilterEndpointTests : IDisposable
{
    private readonly ApiTestFactory _factory;
    private readonly HttpClient _client;

    /// <summary>Spustí pro tento test vlastní API s prázdným úložištěm.</summary>
    public TodoUserFilterEndpointTests()
    {
        _factory = new ApiTestFactory();
        _client = _factory.CreateClient();
    }

    /// <summary>Po testu API zastaví, aby nezůstávalo běžet v paměti.</summary>
    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Fact]
    public async Task GetAll_NoFilter_ReturnsAllTodos()
    {
        var (aliceCompletedId, aliceOpenId, bobOpenId) = await CreateAliceAndBobTodosAsync();

        // Bez filtrů -> všechny tři vytvořené úkoly.
        using var all = await GetTodosAsync("/api/todos");
        Assert.Equal(
            new[] { aliceCompletedId, aliceOpenId, bobOpenId }.Order(),
            GetIds(all).Order());
    }

    [Fact]
    public async Task GetAll_CompletionFilterOnly_ReturnsOpenTodosOfAllUsers()
    {
        var (_, aliceOpenId, bobOpenId) = await CreateAliceAndBobTodosAsync();

        // Pouze isCompleted -> všechny nedokončené úkoly.
        using var open = await GetTodosAsync("/api/todos?isCompleted=false");
        Assert.Equal(
            new[] { aliceOpenId, bobOpenId }.Order(),
            GetIds(open).Order());
    }

    [Fact]
    public async Task GetAll_UserFilterOnly_ReturnsAllTodosOfUser()
    {
        var (aliceCompletedId, aliceOpenId, _) = await CreateAliceAndBobTodosAsync();

        // Pouze userId -> všechny úkoly Alice.
        using var alice = await GetTodosAsync("/api/todos?userId=alice");
        Assert.Equal(
            new[] { aliceCompletedId, aliceOpenId }.Order(),
            GetIds(alice).Order());
    }

    [Fact]
    public async Task GetAll_UserAndCompletionFilter_ReturnsOpenTodosOfUser()
    {
        var (_, aliceOpenId, _) = await CreateAliceAndBobTodosAsync();

        // userId + isCompleted -> pouze nedokončené úkoly Alice.
        using var aliceOpen = await GetTodosAsync(
            "/api/todos?userId=alice&isCompleted=false");

        Assert.Equal(
            new[] { aliceOpenId }.Order(),
            GetIds(aliceOpen).Order());
    }

    [Fact]
    public async Task GetAll_UnknownUser_ReturnsEmptyList()
    {
        await CreateAliceAndBobTodosAsync();

        // Neznámý uživatel -> 200 OK a prázdný seznam.
        using var unknown = await GetTodosAsync("/api/todos?userId=nobody");
        Assert.Empty(unknown.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task GetAll_UserIdInDifferentCase_ReturnsEmptyList()
    {
        await CreateAliceAndBobTodosAsync();

        // Porovnání userId je case-sensitive: alice != Alice.
        using var wrongCase = await GetTodosAsync("/api/todos?userId=Alice");
        Assert.Empty(wrongCase.RootElement.EnumerateArray());
    }

    /// <summary>
    /// Společná výchozí data: Alice má jeden dokončený a jeden rozdělaný úkol, Bob jeden rozdělaný.
    /// Díky tomu je u každého filtru vidět, co má vrátit i co má vynechat.
    /// </summary>
    private async Task<(Guid AliceCompletedId, Guid AliceOpenId, Guid BobOpenId)> CreateAliceAndBobTodosAsync()
    {
        var aliceCompletedId = await CreateTodoAsync("alice", "Alice hotovo");
        var aliceOpenId = await CreateTodoAsync("alice", "Alice rozdělané");
        var bobOpenId = await CreateTodoAsync("bob", "Bob rozdělané");

        using var completed = await _client.PostAsync(
            $"/api/todos/{aliceCompletedId}/complete",
            null);

        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);

        return (aliceCompletedId, aliceOpenId, bobOpenId);
    }

    private async Task<Guid> CreateTodoAsync(string userId, string title)
    {
        var body = JsonSerializer.Serialize(new { userId, title });

        using var response = await _client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, "/api/todos")
            {
                Content = new StringContent(
                    body,
                    Encoding.UTF8,
                    "application/json")
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        return json.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<JsonDocument> GetTodosAsync(string url)
    {
        using var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
    }

    private static Guid[] GetIds(JsonDocument json) =>
        json.RootElement
            .EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToArray();
}

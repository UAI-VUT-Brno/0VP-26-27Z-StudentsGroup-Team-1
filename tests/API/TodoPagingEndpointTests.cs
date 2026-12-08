using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using UAI.ZeroVP.DTO;

namespace UAI.ZeroVP.Tests.API;

/// <summary>Stránkování seznamu úkolů parametry <c>skip</c> a <c>take</c>.</summary>
public sealed class TodoPagingEndpointTests : IClassFixture<ApiTestFactory>
{
    private const string UserId = "strankovani";
    private readonly HttpClient _client;

    public TodoPagingEndpointTests(ApiTestFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task SkipAndTake_ReturnConsecutivePagesOfTheSortedList()
    {
        await EnsureFiveTodosAsync();
        var all = await GetTitlesAsync($"/api/todos?userId={UserId}");

        var firstPage = await GetTitlesAsync($"/api/todos?userId={UserId}&take=2");
        var secondPage = await GetTitlesAsync($"/api/todos?userId={UserId}&skip=2&take=2");
        var lastPage = await GetTitlesAsync($"/api/todos?userId={UserId}&skip=4&take=2");

        Assert.Equal(5, all.Count);
        Assert.Equal(all.Take(2), firstPage);
        Assert.Equal(all.Skip(2).Take(2), secondPage);
        Assert.Equal(all.Skip(4), lastPage);
    }

    [Fact]
    public async Task SkipBeyondTheEnd_ReturnsEmptyList()
    {
        await EnsureFiveTodosAsync();

        Assert.Empty(await GetTitlesAsync($"/api/todos?userId={UserId}&skip=100"));
    }

    [Theory]
    [InlineData("skip=-1")]
    [InlineData("take=0")]
    [InlineData("take=1001")]
    [InlineData("take=abc")]
    public async Task OutOfRangeParameters_Return400(string query)
    {
        using var response = await _client.GetAsync($"/api/todos?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // Kritérium: hláška, kterou klient dostane, zůstává i se zástupnými symboly {1}/{2} slovo od slova stejná.
    [Theory]
    [InlineData("take=0")]
    [InlineData("take=1001")]
    public async Task GetAll_TakeOutOfRange_ReturnsUnchangedMessage(string query)
    {
        using var response = await _client.GetAsync($"/api/todos?{query}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var messages = json.RootElement.GetProperty("errors").GetProperty("take");
        Assert.Equal("Parametr take musí být 1 až 1000.", Assert.Single(messages.EnumerateArray()).GetString());
    }

    private async Task EnsureFiveTodosAsync()
    {
        var existing = await GetTitlesAsync($"/api/todos?userId={UserId}");
        for (var i = existing.Count; i < 5; i++)
        {
            using var response = await _client.PostAsJsonAsync("/api/todos",
                new CreateTodoItemRequest { UserId = UserId, Title = $"Úkol {i}" });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    private async Task<List<string>> GetTitlesAsync(string url)
    {
        using var json = JsonDocument.Parse(await _client.GetStringAsync(url));
        return json.RootElement.EnumerateArray().Select(item => item.GetProperty("title").GetString()!).ToList();
    }
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using UAI.ZeroVP.Data.Abstractions;

namespace UAI.ZeroVP.Tests.API;

/// <summary>Ověření shody HTTP kontraktu pro oba způsoby ukládání.</summary>
public sealed class TodoReliabilityEndpointTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_RepeatedRequest_PreservesVersionAndBothTimes(bool persistent)
    {
        var directory = Path.Combine(Path.GetTempPath(), "uai-reliability", Guid.NewGuid().ToString("N"));
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero));
        try
        {
            using WebApplicationFactory<Program> baseFactory = persistent
                ? new PersistentApiTestFactory(Path.Combine(directory, "todos.json"))
                : new ApiTestFactory();
            using var factory = baseFactory.WithWebHostBuilder(builder =>
                builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(time)));
            using var client = factory.CreateClient();
            using var created = await client.PostAsJsonAsync("/api/todos", new { userId = "demo", title = "Úkol", dueAtUtc = (string?)null });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var location = created.Headers.Location!;
            time.Advance(TimeSpan.FromHours(1));
            using var first = await client.PostAsync(location + "/complete", null);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var repository = factory.Services.GetRequiredService<ITodoRepository>();
            var id = Guid.Parse(location.ToString().Split('/')[^1]);
            var completed = await repository.GetByIdAsync(id);
            Assert.NotNull(completed);
            Assert.Equal(1, completed.Version);
            Assert.Equal(time.GetUtcNow(), completed.CompletedAtUtc);
            Assert.Equal(time.GetUtcNow(), completed.UpdatedAtUtc);

            time.Advance(TimeSpan.FromHours(1));
            using var repeated = await client.PostAsync(location + "/complete", null);
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            Assert.Equal(await first.Content.ReadAsStringAsync(), await repeated.Content.ReadAsStringAsync());
            Assert.Equal(completed, await repository.GetByIdAsync(id));

            // Běžný PUT stále uloží změnu a zvýší verzi; null je platný termín.
            using var updated = await client.PutAsJsonAsync(location, new { title = "Úkol", dueAtUtc = (string?)null, isCompleted = true });
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            Assert.Equal(2, (await repository.GetByIdAsync(id))!.Version);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Repeat_NullFirstDueDate_IsRejected()
    {
        using var factory = new ApiTestFactory();
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/todos/repeat",
            new { userId = "demo", title = "Úkol", firstDueAtUtc = (string?)null, repeatCount = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

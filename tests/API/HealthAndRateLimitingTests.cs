using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;

namespace UAI.ZeroVP.Tests.API;

/// <summary>
/// <c>/health</c> ověřuje i úložiště úkolů a omezení počtu požadavků vrací <c>429</c>.
/// </summary>
public sealed class HealthAndRateLimitingTests
{
    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(10, 0)]
    [InlineData(10, -1)]
    public void RateLimit_InvalidEnabledSettings_FailsStartup(int permitLimit, int windowSeconds)
    {
        using var factory = new ApiTestFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "true");
            builder.UseSetting("RateLimiting:PermitLimit", permitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("RateLimiting:WindowSeconds", windowSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("RateLimiting:PermitLimit", exception.Message);
        Assert.Contains("RateLimiting:WindowSeconds", exception.Message);
    }

    [Fact]
    public async Task RateLimit_DisabledWithInvalidSettings_StartsAndServesRequests()
    {
        using var factory = new ApiTestFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "false");
            builder.UseSetting("RateLimiting:PermitLimit", "0");
            builder.UseSetting("RateLimiting:WindowSeconds", "-1");
        });
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/todos");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Health_WorkingStorage_ReturnsHealthy()
    {
        using var factory = new ApiTestFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Health_BrokenStorage_Returns503Unhealthy()
    {
        using var factory = new ApiTestFactory().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<ITodoRepository, BrokenRepository>()));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RateLimit_Exceeded_Returns429ProblemWithRetryAfter()
    {
        using var factory = CreateFactoryWithLimit(permitLimit: 3);
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            using var allowed = await client.GetAsync("/api/todos");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var rejected = await client.GetAsync("/api/todos");

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(rejected.Headers.RetryAfter);
        using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task RateLimit_DoesNotApplyToHealth()
    {
        // HEALTHCHECK Dockeru nesmí kontejner označit za nezdravý jen kvůli limitu požadavků.
        using var factory = CreateFactoryWithLimit(permitLimit: 1);
        using var client = factory.CreateClient();

        for (var i = 0; i < 5; i++)
        {
            using var response = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task RateLimit_Disabled_AllowsMoreRequestsThanTheLimit()
    {
        using var factory = new ApiTestFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "false");
            builder.UseSetting("RateLimiting:PermitLimit", "1");
        });
        using var client = factory.CreateClient();

        for (var i = 0; i < 5; i++)
        {
            using var response = await client.GetAsync("/api/todos");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CreateFactoryWithLimit(int permitLimit) =>
        new ApiTestFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:PermitLimit", permitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("RateLimiting:WindowSeconds", "60");
        });

    /// <summary>Úložiště, které nefunguje – jako nedostupný svazek se souborem úkolů.</summary>
    private sealed class BrokenRepository : ITodoRepository
    {
        public Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default) => throw Failure();

        public Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => throw Failure();

        public Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default) => throw Failure();

        public Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default) => throw Failure();

        public Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default) => throw Failure();

        public Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default) => throw Failure();

        public Task<int> CountAsync(CancellationToken cancellationToken = default) => throw Failure();

        private static IOException Failure() => new("Svazek s úložištěm není dostupný.");
    }
}

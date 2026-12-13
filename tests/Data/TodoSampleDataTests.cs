using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.DependencyInjection;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.SampleData;

namespace UAI.ZeroVP.Tests.Data;

/// <summary>
/// Ukázkové úkoly. Dřív je vkládalo samo <see cref="InMemoryTodoRepository"/>; teď je úložiště
/// dostává jako počáteční úkoly a vkládá je registrace do DI (nebo úložiště nad souborem JSON).
/// </summary>
public sealed class TodoSampleDataTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_RepositoryWithSampleData_HasFourItems()
    {
        var repository = new InMemoryTodoRepository(TodoSampleData.Create(Now));

        Assert.Equal(4, await repository.CountAsync());
    }

    [Fact]
    public async Task AddInMemoryTodoData_DefaultOptions_SeedsSampleData()
    {
        // Ukázková data jsou zapnutá ve výchozím nastavení (InMemoryTodoOptions.SeedSampleData).
        using var provider = new ServiceCollection().AddInMemoryTodoData().BuildServiceProvider();
        var repository = provider.GetRequiredService<ITodoRepository>();

        Assert.Equal(4, await repository.CountAsync());
    }

    [Fact]
    public async Task AddInMemoryTodoData_InjectedTimeProvider_SampleItemsAreFromItsPast()
    {
        var timeProvider = new FakeTimeProvider(Now);
        using var provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(timeProvider)
            .AddInMemoryTodoData()
            .BuildServiceProvider();
        var repository = provider.GetRequiredService<ITodoRepository>();

        // Ukázkové úkoly vznikly "v minulosti" vůči podvrženému času, ne vůči skutečným hodinám.
        var items = await repository.GetAllAsync();
        Assert.All(items, item => Assert.InRange(item.CreatedAtUtc, Now.AddDays(-2), Now));
    }

    [Fact]
    public async Task Create_CompletedItems_HaveCompletionTime()
    {
        var repository = new InMemoryTodoRepository(TodoSampleData.Create(Now));

        var items = await repository.GetAllAsync();

        Assert.Contains(items, item => item.IsCompleted);
        Assert.All(items, item => Assert.Equal(item.IsCompleted, item.CompletedAtUtc is not null));
    }

    [Fact]
    public void Create_AllItems_BelongToSampleUser()
    {
        Assert.All(TodoSampleData.Create(Now), item => Assert.Equal(TodoSampleData.UserId, item.UserId));
    }
}

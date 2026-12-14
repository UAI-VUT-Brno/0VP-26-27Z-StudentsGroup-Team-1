using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.JsonFile;
using UAI.ZeroVP.Data.SampleData;

namespace UAI.ZeroVP.Data.DependencyInjection;

/// <summary>
/// Registers the data layer in the DI container.
/// The API then knows only <see cref="ITodoRepository"/>, not the class behind it.
/// In both cases the class behind it is <see cref="InMemoryTodoRepository"/>.
/// </summary>
public static class DataServiceCollectionExtensions
{
    /// <summary>
    /// Registers a repository that keeps the tasks only in memory. They are lost when the app stops.
    /// <para>
    /// It is a singleton because the repository object itself holds the tasks:
    /// a new object per request would always be empty.
    /// </para>
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional change of the settings, for example turning off the sample data.</param>
    public static IServiceCollection AddInMemoryTodoData(
        this IServiceCollection services,
        Action<InMemoryTodoOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new InMemoryTodoOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<ITodoRepository>(sp =>
            new InMemoryTodoRepository(CreateInitialItems(sp)));

        return services;
    }

    /// <summary>
    /// Registers a repository that keeps the tasks in memory and in a JSON file shared by all instances of the API.
    /// <list type="bullet">
    /// <item><see cref="JsonFileTodoRepository"/> works with the file.</item>
    /// <item><see cref="InMemoryTodoRepository"/> is the <see cref="ITodoRepository"/>: it loads the file
    /// when it is created, saves every change, and saves one last time when the DI container disposes it
    /// as the app stops.</item>
    /// </list>
    /// When the file does not exist yet or is broken, the repository starts with the sample data
    /// (if <see cref="InMemoryTodoOptions.SeedSampleData"/> is on) or with no tasks.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configureStorage">The settings of the file; the path is required.</param>
    /// <param name="configure">Optional change of the settings, for example turning off the sample data.</param>
    public static IServiceCollection AddJsonFileTodoData(
        this IServiceCollection services,
        Action<JsonFileTodoOptions> configureStorage,
        Action<InMemoryTodoOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureStorage);

        var storageOptions = new JsonFileTodoOptions();
        configureStorage(storageOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageOptions.FilePath, nameof(configureStorage));

        var options = new InMemoryTodoOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton(storageOptions);
        services.AddSingleton(sp => new JsonFileTodoRepository(
            sp.GetRequiredService<JsonFileTodoOptions>(),
            sp.GetService<ILogger<JsonFileTodoRepository>>() ?? NullLogger<JsonFileTodoRepository>.Instance,
            sp.GetService<TimeProvider>()));
        services.AddSingleton<ITodoRepository>(sp => new InMemoryTodoRepository(
            sp.GetRequiredService<JsonFileTodoRepository>(),
            CreateInitialItems(sp),
            sp.GetService<ILogger<InMemoryTodoRepository>>()));

        return services;
    }

    /// <summary>
    /// The tasks a new repository starts with: the sample data when they are turned on, otherwise none.
    /// The sample data are added here, not by the repository, because they are not part of storing tasks.
    /// </summary>
    private static IReadOnlyList<TodoItem> CreateInitialItems(IServiceProvider services)
    {
        var seedSampleData = services.GetRequiredService<InMemoryTodoOptions>().SeedSampleData;
        var nowUtc = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

        return seedSampleData ? TodoSampleData.Create(nowUtc) : [];
    }
}

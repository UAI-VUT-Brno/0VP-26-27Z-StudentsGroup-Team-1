using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.JsonFile;

namespace UAI.ZeroVP.Tests.Data;

/// <summary>
/// Soubor JSON s úkoly: uložení a zpětné načtení, chybějící soubor, poškozený soubor.
/// Každý test pracuje ve vlastní dočasné složce, kterou na konci smaže.
/// </summary>
public sealed class JsonFileTodoRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uai-zerovp-json-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeLogger<JsonFileTodoRepository> _logger = new();

    private string FilePath => Path.Combine(_directory, "todos.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private JsonFileTodoRepository CreateJsonRepository(string? filePath = null) =>
        new(new JsonFileTodoOptions { FilePath = filePath ?? FilePath }, _logger, new FakeTimeProvider(Now));

    private void WriteFile(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, content);
    }

    private static TodoItem CreateItem(string title = "Úkol") => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        CreatedAtUtc = Now,
        UpdatedAtUtc = Now
    };

    #region Konstruktor

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_MissingFilePath_Throws(string? filePath)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            new JsonFileTodoRepository(new JsonFileTodoOptions { FilePath = filePath }, _logger));
    }

    #endregion

    #region Uložení a načtení

    [Fact]
    public void SaveThenLoad_ReturnsAllFields()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            UserId = "jan.novak",
            Title = "Napsat Dockerfile",
            Description = "Vícefázový build",
            Priority = TodoItemPriority.High,
            IsCompleted = true,
            DueAtUtc = Now.AddDays(7),
            CreatedAtUtc = Now.AddDays(-1),
            CompletedAtUtc = Now,
            UpdatedAtUtc = Now
        };

        CreateJsonRepository().Save([item]);
        var loaded = Assert.Single(CreateJsonRepository().GetStoredItems()!);

        Assert.Equivalent(item, loaded, strict: true);
    }

    [Fact]
    public void Load_FileFromBeforeUsers_LoadsTasksWithoutUser()
    {
        // Soubor uložený před zavedením userId toto pole nemá – úkoly se musí načíst dál.
        WriteFile("""[{"id": "0f8fad5b-d9cb-469f-a165-70867728950e", "title": "Starý úkol", "createdAtUtc": "2026-10-26T12:00:00Z"}]""");

        var loaded = Assert.Single(CreateJsonRepository().GetStoredItems()!);

        Assert.Equal("Starý úkol", loaded.Title);
        Assert.Null(loaded.UserId);
        Assert.Equal(0, loaded.Version);
        Assert.Equal(default, loaded.UpdatedAtUtc);
    }

    [Fact]
    public void SaveThenLoad_KeepsAllItems()
    {
        var items = new[] { CreateItem("A"), CreateItem("B"), CreateItem("C") };

        CreateJsonRepository().Save(items);
        var loaded = CreateJsonRepository().GetStoredItems()!;

        Assert.Equal(items.Select(item => item.Id).Order(), loaded.Select(item => item.Id).Order());
    }

    [Fact]
    public void SaveThenLoad_EmptyList_ReturnsEmptyList()
    {
        CreateJsonRepository().Save([]);

        Assert.Empty(CreateJsonRepository().GetStoredItems()!);
    }

    [Fact]
    public void Save_CreatesMissingDirectory()
    {
        var nestedPath = Path.Combine(_directory, "a", "b", "todos.json");

        CreateJsonRepository(nestedPath).Save([CreateItem()]);

        Assert.True(File.Exists(nestedPath));
    }

    [Fact]
    public void Save_OverwritesPreviousContentAndLeavesNoTempFile()
    {
        var json = CreateJsonRepository();
        json.Save([CreateItem("Starý")]);

        var newItem = CreateItem("Nový");
        json.Save([newItem]);

        Assert.Equal(newItem.Id, Assert.Single(json.GetStoredItems()!).Id);
        Assert.Equal(["todos.json"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public void Save_WritesReadableJson()
    {
        var item = CreateItem();
        item = item with { Priority = TodoItemPriority.High };

        CreateJsonRepository().Save([item]);
        var json = File.ReadAllText(FilePath);

        // Stejné konvence jako API – soubor se dá prohlédnout i opravit ručně.
        Assert.Contains("\"title\": \"Úkol\"", json);
        Assert.Contains("\"priority\": \"High\"", json);
    }

    [Fact]
    public void Save_LogsCount()
    {
        CreateJsonRepository().Save([CreateItem(), CreateItem()]);

        Assert.Contains("Saved 2 tasks", _logger.LatestRecord.Message);
    }

    #endregion

    #region Chybějící soubor

    [Fact]
    public void Load_MissingFile_ReturnsNullAndCreatesNothing()
    {
        Assert.Null(CreateJsonRepository().GetStoredItems());
        Assert.False(Directory.Exists(_directory));
        Assert.Equal(LogLevel.Information, _logger.LatestRecord.Level);
    }

    #endregion

    #region Poškozený soubor

    [Theory]
    [InlineData("\"priority\":99", "priority")]
    [InlineData("\"version\":-1", "version")]
    [InlineData("\"title\":\"   \"", "title")]
    [InlineData("\"isCompleted\":true", "completedAtUtc")]
    [InlineData("\"completedAtUtc\":\"2026-10-26T12:00:00Z\"", "isCompleted")]
    public void Load_InvalidPersistedRecord_BacksUpAndReportsReason(string field, string reason)
    {
        WriteFile("[{\"id\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"title\":\"Úkol\",\"createdAtUtc\":\"2026-10-26T12:00:00Z\"," + field + "}]");
        var original = File.ReadAllText(FilePath);

        Assert.Null(CreateJsonRepository().GetStoredItems());

        Assert.Contains(reason, _logger.LatestRecord.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(_directory, "*.corrupt-*"))));
    }

    [Fact]
    public void Load_TwoCorruptFilesAtSameTime_PreservesBothOriginals()
    {
        var json = CreateJsonRepository();
        WriteFile("{ první");
        Assert.Null(json.GetStoredItems());
        WriteFile("{ druhý");
        Assert.Null(json.GetStoredItems());

        var backups = Directory.GetFiles(_directory, "*.corrupt-*");
        Assert.Equal(2, backups.Length);
        Assert.Equal(new[] { "{ druhý", "{ první" }.Order(), backups.Select(File.ReadAllText).Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ tohle není JSON")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{\"title\": \"Bez Id a data vytvoření\"}]")]
    [InlineData("[{\"id\": \"0f8fad5b-d9cb-469f-a165-70867728950e\", \"title\": null, \"createdAtUtc\": \"2026-10-26T12:00:00Z\"}]")]
    [InlineData("[{\"id\": \"0f8fad5b-d9cb-469f-a165-70867728950e\", \"title\": \"A\", \"priority\": \"Urgent\", \"createdAtUtc\": \"2026-10-26T12:00:00Z\"}]")]
    public void Load_CorruptedFile_ReturnsNullAndLogsError(string content)
    {
        WriteFile(content);

        Assert.Null(CreateJsonRepository().GetStoredItems());

        var record = _logger.LatestRecord;
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Contains(FilePath, record.Message);
    }

    [Fact]
    public void Load_DuplicateIds_IsTreatedAsCorrupted()
    {
        var item = CreateItem();
        CreateJsonRepository().Save([item]);
        var single = File.ReadAllText(FilePath).Trim().TrimStart('[').TrimEnd(']');
        WriteFile($"[{single},{single}]");

        Assert.Null(CreateJsonRepository().GetStoredItems());
        Assert.Equal(LogLevel.Error, _logger.LatestRecord.Level);
    }

    [Fact]
    public void Load_CorruptedFile_IsMovedAsideSoTheNextSaveKeepsIt()
    {
        WriteFile("{ poškozeno");
        var json = CreateJsonRepository();

        json.GetStoredItems();
        json.Save([CreateItem()]);

        var backupPath = Assert.Single(Directory.GetFiles(_directory, "todos.json.corrupt-20261026T120000Z-*"));
        Assert.Equal("{ poškozeno", File.ReadAllText(backupPath));
        Assert.Single(json.GetStoredItems()!);
        Assert.Contains(backupPath, _logger.Collector.GetSnapshot().Single(r => r.Level == LogLevel.Error).Message);
    }

    #endregion
}

using Microsoft.Extensions.Logging.Testing;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.JsonFile;
using UAI.ZeroVP.Data.SampleData;

namespace UAI.ZeroVP.Tests.Data;

/// <summary>
/// <see cref="InMemoryTodoRepository"/> nad sdíleným souborem JSON. Dvě instance API se tu simulují
/// dvěma repozitáři nad stejným souborem – každý má vlastní zámek v procesu, takže se hlídají jen
/// zámkem souboru, stejně jako dva samostatné procesy.
/// <para>
/// Souběžné zápisy čekají na zámek souboru s časovým limitem. Zámek nemá frontu, takže čekající
/// instance často počká, až druhá zpracuje všechny své zápisy, a doba čekání roste se zátěží
/// počítače. Souběžně s ostatními testy se tak mohla dostat přes limit; proto třída běží samostatně.
/// </para>
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public sealed class SharedJsonFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uai-zerovp-json-tests", Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_directory, "todos.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private InMemoryTodoRepository CreateRepository(bool seedSampleData = false, TimeSpan? lockTimeout = null)
    {
        var storageOptions = new JsonFileTodoOptions { FilePath = FilePath };
        if (lockTimeout is not null)
        {
            storageOptions.LockTimeout = lockTimeout.Value;
        }

        // Konstruktor hned načte soubor (a chybějící založí), stejně jako při startu API.
        return new InMemoryTodoRepository(
            new JsonFileTodoRepository(storageOptions, new FakeLogger<JsonFileTodoRepository>()),
            seedSampleData ? TodoSampleData.Create(DateTimeOffset.UtcNow) : []);
    }

    private static TodoItem CreateItem(string title = "Úkol") => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        CreatedAtUtc = DateTimeOffset.UtcNow
    };

    #region Sdílení mezi instancemi

    [Fact]
    public async Task Add_ThroughOneInstance_IsVisibleThroughAnother()
    {
        var instanceA = CreateRepository();
        var instanceB = CreateRepository();
        var item = CreateItem("Z instance A");

        await instanceA.AddAsync(item);

        Assert.Equal(item.Id, Assert.Single(await instanceB.GetAllAsync()).Id);
        Assert.NotNull(await instanceB.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task UpdateAndDelete_ThroughOneInstance_AreVisibleThroughAnother()
    {
        var instanceA = CreateRepository();
        var instanceB = CreateRepository();
        var kept = CreateItem("Zůstane");
        var deleted = CreateItem("Smaže se");
        await instanceA.AddRangeAsync([kept, deleted]);

        kept = kept.Complete(kept.CreatedAtUtc);
        Assert.NotNull(await instanceB.UpdateAsync(kept));
        Assert.True(await instanceB.DeleteAsync(deleted.Id));

        var remaining = Assert.Single(await instanceA.GetAllAsync());
        Assert.Equal(kept.Id, remaining.Id);
        Assert.True(remaining.IsCompleted);
    }

    [Fact]
    public async Task Update_FromStaleVersionInAnotherInstance_ThrowsAndKeepsTheFirstChange()
    {
        // Dvě instance API načtou stejný úkol. Druhá změna nesmí přepsat první (lost update).
        var instanceA = CreateRepository();
        var instanceB = CreateRepository();
        var item = CreateItem("Původní");
        await instanceA.AddAsync(item);
        var readByA = (await instanceA.GetByIdAsync(item.Id))!;
        var readByB = (await instanceB.GetByIdAsync(item.Id))!;

        readByA = readByA with { Title = "Změna z instance A" };
        Assert.NotNull(await instanceA.UpdateAsync(readByA));

        readByB = readByB with { Title = "Změna z instance B" };
        await Assert.ThrowsAsync<TodoConcurrencyException>(() => instanceB.UpdateAsync(readByB));

        var stored = (await instanceB.GetByIdAsync(item.Id))!;
        Assert.Equal("Změna z instance A", stored.Title);
        Assert.Equal(1, stored.Version);
    }

    [Fact]
    public async Task Delete_FromStaleVersionInAnotherInstance_ThrowsAndKeepsTheTask()
    {
        // Instance B načte úkol, instance A ho změní. B pak nesmí smazat úkol, jehož změnu neviděla.
        var instanceA = CreateRepository();
        var instanceB = CreateRepository();
        var item = CreateItem("Původní");
        await instanceA.AddAsync(item);
        var readByB = (await instanceB.GetByIdAsync(item.Id))!;
        Assert.NotNull(await instanceA.UpdateAsync(item with { Title = "Změna z instance A" }));

        await Assert.ThrowsAsync<TodoConcurrencyException>(
            () => instanceB.DeleteAsync(item.Id, expectedVersion: readByB.Version));

        Assert.NotNull(await instanceA.GetByIdAsync(item.Id));
    }

    [Fact]
    public async Task Load_FileWithoutVersion_StartsAtVersionZero()
    {
        // Soubor uložený před zavedením verzí pole "version" nemá.
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(FilePath,
            $$"""[{"id":"{{id}}","title":"Starý úkol","priority":"Normal","isCompleted":false,"createdAtUtc":"2026-10-01T08:00:00+00:00","updatedAtUtc":"2026-10-01T08:00:00+00:00"}]""");
        var repository = CreateRepository();

        var item = (await repository.GetByIdAsync(id))!;
        Assert.Equal(0, item.Version);

        item = item with { Title = "Upravený starý úkol" };
        Assert.NotNull(await repository.UpdateAsync(item));
        Assert.Equal(1, (await repository.GetByIdAsync(id))!.Version);
    }

    [Fact]
    public async Task UpdateAsync_Success_DoesNotChangeInput()
    {
        var repository = CreateRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        var saved = await repository.UpdateAsync(item);

        Assert.NotNull(saved);
        Assert.NotSame(item, saved);
        Assert.Equal(0, item.Version);
    }

    #endregion

    #region Aktuální obsah souboru

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalEdit_WithSameLengthAndTimestamp_IsReadAndPreserved(bool mutateFirst)
    {
        var repository = CreateRepository();
        var item = CreateItem("AAAA");
        await repository.AddAsync(item);
        var timestamp = File.GetLastWriteTimeUtc(FilePath);
        var json = await File.ReadAllTextAsync(FilePath);
        await File.WriteAllTextAsync(FilePath, json.Replace("AAAA", "BBBB", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(FilePath, timestamp);
        Assert.Equal(json.Length, (await File.ReadAllTextAsync(FilePath)).Length);

        if (mutateFirst)
        {
            await repository.AddAsync(CreateItem("Další"));
        }

        Assert.Equal("BBBB", (await repository.GetByIdAsync(item.Id))!.Title);
        await repository.AddAsync(CreateItem("Poslední"));
        Assert.Equal("BBBB", (await CreateRepository().GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task Read_AfterManualEditOfTheFile_SeesTheEdit()
    {
        // Každé čtení musí načíst aktuální obsah souboru.
        var repository = CreateRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);
        Assert.Equal("Původní", (await repository.GetByIdAsync(item.Id))!.Title);

        var json = await File.ReadAllTextAsync(FilePath);
        await File.WriteAllTextAsync(FilePath, json.Replace("Původní", "Upraveno ručně", StringComparison.Ordinal));

        Assert.Equal("Upraveno ručně", (await repository.GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task Read_AfterWriteOfAnotherInstance_SeesTheWrite()
    {
        var instanceA = CreateRepository();
        var instanceB = CreateRepository();
        var item = CreateItem("Původní");
        await instanceA.AddAsync(item);
        Assert.NotNull(await instanceA.GetByIdAsync(item.Id));

        var readByB = (await instanceB.GetByIdAsync(item.Id))!;
        readByB = readByB with { Title = "Změna z instance B" };
        await instanceB.UpdateAsync(readByB);

        Assert.Equal("Změna z instance B", (await instanceA.GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task FailedUpdate_DoesNotChangeStoredData()
    {
        var repository = CreateRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);
        var stale = item.Clone();
        item = item with { Title = "Uloženo" };
        await repository.UpdateAsync(item);

        stale = stale with { Title = "Neuloží se" };
        await Assert.ThrowsAsync<TodoConcurrencyException>(() => repository.UpdateAsync(stale));

        Assert.Equal("Uloženo", (await repository.GetByIdAsync(item.Id))!.Title);
        Assert.Equal("Uloženo", (await CreateRepository().GetByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task UpdateAsync_ModifyingResult_DoesNotChangeStoredData()
    {
        // Změna vrácené hodnoty nesmí ovlivnit uložený úkol.
        var repository = CreateRepository();
        var item = CreateItem("Původní");
        await repository.AddAsync(item);

        var saved = await repository.UpdateAsync(item);
        Assert.NotNull(saved);
        var changed = saved with { Title = "Změněno bez UpdateAsync" };

        var stored = await repository.GetByIdAsync(item.Id);
        Assert.NotNull(stored);
        Assert.Equal("Původní", stored.Title);
    }

    [Fact]
    public async Task ConcurrentWrites_FromTwoInstances_LoseNoTask()
    {
        const int tasksPerInstance = 25;
        var instanceA = CreateRepository();
        var instanceB = CreateRepository();

        // Obě instance zapisují současně. Bez zámku by si navzájem přepisovaly soubor
        // a část úkolů by zmizela.
        await Task.WhenAll(
            Enumerable.Range(0, tasksPerInstance).SelectMany(_ => new[]
            {
                Task.Run(() => instanceA.AddAsync(CreateItem("A"))),
                Task.Run(() => instanceB.AddAsync(CreateItem("B")))
            }));

        Assert.Equal(2 * tasksPerInstance, await CreateRepository().CountAsync());
    }

    #endregion

    #region Start a vypnutí (zrození a smrt)

    [Fact]
    public async Task Constructor_LoadsTheTasksAlreadyInTheFile()
    {
        var item = CreateItem("Z minulého běhu");
        new JsonFileTodoRepository(new JsonFileTodoOptions { FilePath = FilePath }, new FakeLogger<JsonFileTodoRepository>())
            .Save([item]);

        // Ukázková data se použijí jen pro soubor, který ještě neexistuje.
        var repository = CreateRepository(seedSampleData: true);

        Assert.Equal(item.Id, Assert.Single(await repository.GetAllAsync()).Id);
    }

    [Fact]
    public async Task Dispose_WritesTheTasksFromMemoryToTheFile()
    {
        var repository = CreateRepository();
        var item = CreateItem("Přežije vypnutí");
        await repository.AddAsync(item);
        File.Delete(FilePath); // soubor někdo smazal, zatímco aplikace běžela

        repository.Dispose();

        Assert.Equal(item.Id, Assert.Single(await CreateRepository().GetAllAsync()).Id);
    }

    [Fact]
    public async Task Dispose_KeepsTheTasksAnotherInstanceSaved()
    {
        // Vypínaná instance soubor naposledy četla dřív, než druhá instance přidala úkol.
        var stopping = CreateRepository();
        var running = CreateRepository();
        var item = CreateItem("Z druhé instance");
        await running.AddAsync(item);

        stopping.Dispose();

        Assert.Equal(item.Id, Assert.Single(await CreateRepository().GetAllAsync()).Id);
    }

    [Fact]
    public async Task StartAndShutdown_AreLogged()
    {
        var logger = new FakeLogger<InMemoryTodoRepository>();
        var repository = new InMemoryTodoRepository(
            new JsonFileTodoRepository(new JsonFileTodoOptions { FilePath = FilePath }, new FakeLogger<JsonFileTodoRepository>()),
            initialItems: [],
            logger);
        await repository.AddAsync(CreateItem());

        repository.Dispose();

        var messages = logger.Collector.GetSnapshot().Select(record => record.Message).ToList();
        Assert.Equal($"Started with 0 tasks from {FilePath}.", messages[0]);
        Assert.Equal($"Saved 1 tasks to {FilePath} on shutdown.", messages[^1]);
    }

    [Fact]
    public void Dispose_WithoutFile_DoesNotCreateOne()
    {
        new InMemoryTodoRepository([CreateItem()]).Dispose();

        Assert.False(Directory.Exists(_directory));
    }

    #endregion

    #region Chybějící soubor

    [Fact]
    public async Task MissingFile_SampleDataAreCreatedOnceAndShared()
    {
        var instanceA = CreateRepository(seedSampleData: true);
        var instanceB = CreateRepository(seedSampleData: true);

        var first = await instanceA.GetAllAsync();
        var second = await instanceB.GetAllAsync();

        // Ukázková data se do souboru uloží hned při prvním čtení – jinak by každé čtení
        // vytvořilo nové úkoly s jinými identifikátory.
        Assert.Equal(4, first.Count);
        Assert.Equal(first.Select(item => item.Id), second.Select(item => item.Id));
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public async Task FailedWrite_LeavesTheFileUnchanged()
    {
        var repository = CreateRepository();
        var item = CreateItem();
        await repository.AddAsync(item);

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddRangeAsync([CreateItem(), item]));

        Assert.Equal(item.Id, Assert.Single(await CreateRepository().GetAllAsync()).Id);
    }

    #endregion

    #region Zámek

    [Theory]
    [InlineData(unchecked((int)0x80070020), true, false)]
    [InlineData(unchecked((int)0x80070021), true, false)]
    [InlineData(11, false, true)]
    [InlineData(unchecked((int)0x80070070), false, false)]
    [InlineData(unchecked((int)0x80070003), false, false)]
    [InlineData(unchecked((int)0x80130020), false, false)]
    [InlineData(5, false, false)]
    [InlineData(28, false, false)]
    public void LockErrors_OnlyPlatformContentionIsRetried(int error, bool windows, bool linux)
    {
        // Plný disk, chybějící cesta a EIO nejsou obsazený zámek; text chyby nerozhoduje.
        var exception = new IOException("Soubor nelze otevřít.", error);
        var expected = OperatingSystem.IsWindows() ? windows : OperatingSystem.IsLinux() && linux;
        Assert.Equal(expected, JsonFileTodoRepository.IsLockContention(exception));
    }

    [Fact]
    public async Task LockedFile_CancellationWhileWaiting_IsObserved()
    {
        var repository = CreateRepository();
        await using var held = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var cancellation = new CancellationTokenSource();
        var pending = repository.CountAsync(cancellation.Token);
        Assert.False(pending.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task LockPathIsDirectory_PropagatesErrorWithoutTimeout()
    {
        Directory.CreateDirectory(FilePath + ".lock");
        var exception = await Record.ExceptionAsync(() => CreateRepository(lockTimeout: TimeSpan.Zero).CountAsync());
        Assert.NotNull(exception);
        Assert.IsNotType<TimeoutException>(exception);
        Assert.True(exception is IOException or UnauthorizedAccessException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_DiskFailure_PreservesFileAndObservableState(bool replacementFailure)
    {
        var repository = CreateRepository();
        var item = CreateItem();
        await repository.AddAsync(item);
        var original = await File.ReadAllTextAsync(FilePath);
        if (replacementFailure && !OperatingSystem.IsWindows())
        {
            // Unix dovoluje přejmenovat otevřený soubor; výměnu zablokuje oprávnění adresáře.
            var mode = File.GetUnixFileMode(_directory);
            await File.WriteAllTextAsync(FilePath + ".tmp", "");
            File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => repository.UpdateAsync(item with { Title = "Změna" }));
            }
            finally
            {
                File.SetUnixFileMode(_directory, mode);
            }
        }
        else if (replacementFailure)
        {
            using var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var failure = await Record.ExceptionAsync(() => repository.UpdateAsync(item with { Title = "Změna" }));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.True(File.Exists(FilePath + ".tmp"));
        }
        else
        {
            Directory.CreateDirectory(FilePath + ".tmp");
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => repository.UpdateAsync(item with { Title = "Změna" }));
            Directory.Delete(FilePath + ".tmp");
        }

        if (replacementFailure)
        {
            Assert.Contains("Změna", await File.ReadAllTextAsync(FilePath + ".tmp"), StringComparison.Ordinal);
        }
        Assert.Equal(original, await File.ReadAllTextAsync(FilePath));
        Assert.Equal(item, await repository.GetByIdAsync(item.Id));
        Assert.Equal(item, await CreateRepository().GetByIdAsync(item.Id));
        Assert.NotNull(await repository.UpdateAsync(item with { Title = "Další pokus" }));
    }

    [Fact]
    public async Task LockedFile_WaitsUntilTheOtherInstanceReleasesIt()
    {
        var repository = CreateRepository();
        Directory.CreateDirectory(_directory);
        var otherInstance = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var adding = repository.AddAsync(CreateItem());
        Assert.False(adding.IsCompleted);

        await otherInstance.DisposeAsync();
        await adding;

        Assert.Equal(1, await repository.CountAsync());
    }

    [Fact]
    public async Task LockedFile_ThrowsTimeoutWhenItIsNotReleased()
    {
        var repository = CreateRepository(lockTimeout: TimeSpan.FromMilliseconds(100));
        Directory.CreateDirectory(_directory);
        await using var otherInstance = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        await Assert.ThrowsAsync<TimeoutException>(() => repository.CountAsync());
    }

    [Fact]
    public async Task CancelledToken_ThrowsWithoutTouchingTheFile()
    {
        // Soubor založí už konstruktor; zrušená operace pak na něj nesmí sáhnout.
        var repository = CreateRepository();
        var writtenAt = File.GetLastWriteTimeUtc(FilePath);
        var content = await File.ReadAllTextAsync(FilePath);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.AddAsync(CreateItem(), cancellation.Token));
        Assert.Equal(content, await File.ReadAllTextAsync(FilePath));
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(FilePath));
    }

    #endregion
}

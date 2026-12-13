using System.Diagnostics;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.SampleData;

namespace UAI.ZeroVP.Data.JsonFile;

/// <summary>
/// Úložiště úkolů nad jedním souborem JSON, který může sdílet několik běžících instancí API.
/// <para>
/// Každá operace si soubor zamkne, přečte aktuální obsah, provede změnu a – jde-li o zápis –
/// soubor hned uloží. Instance tak vidí změny ostatních a souběžné zápisy se nepřepisují.
/// </para>
/// <para>
/// Samotné operace (řazení, filtr, "všechno, nebo nic" u dávky, kontrola verze) dělá
/// <see cref="TodoCollection"/> naplněná úkoly ze souboru – stejná, jakou používá
/// <see cref="InMemoryTodoRepository"/>. Tato třída k ní přidává jen zámek a práci se souborem.
/// </para>
/// </summary>
public sealed class JsonFileTodoRepository : ITodoRepository
{
    // Jak často se znovu zkouší zamknout soubor, který drží jiná instance.
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(10);

    private readonly JsonFileTodoStore _store;
    private readonly InMemoryTodoOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _lockTimeout;
    private readonly string _lockFilePath;

    // Požadavky uvnitř jednoho procesu se řadí tady a na zámek souboru nečekají ve smyčce.
    private readonly SemaphoreSlim _processLock = new(1, 1);

    // Úkoly z posledního čtení nebo zápisu této instance. Čte a mění se jen pod _processLock.
    private Snapshot? _snapshot;

    /// <summary>Vytvoří úložiště nad souborem, se kterým pracuje <paramref name="store"/>.</summary>
    /// <param name="store">Čtení a zápis souboru s úkoly.</param>
    /// <param name="storageOptions">Nastavení souboru – z něj se bere čekání na zámek.</param>
    /// <param name="options">Zda začít ukázkovými daty, když soubor ještě neexistuje nebo je poškozený.</param>
    /// <param name="timeProvider">Zdroj času – umožňuje čas podvrhnout v testech.</param>
    public JsonFileTodoRepository(
        JsonFileTodoStore store,
        JsonFileTodoOptions storageOptions,
        InMemoryTodoOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(storageOptions);

        _store = store;
        _options = options ?? new InMemoryTodoOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lockTimeout = storageOptions.LockTimeout;
        _lockFilePath = store.FilePath + ".lock";
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TodoItem>> GetAllAsync(string? userId = null, bool? isCompleted = null, CancellationToken cancellationToken = default) =>
        ExecuteAsync(tasks => tasks.GetAll(userId, isCompleted), isWrite: false, cancellationToken);

    /// <inheritdoc />
    public Task<TodoItem?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        ExecuteAsync(tasks => tasks.GetById(id), isWrite: false, cancellationToken);

    /// <inheritdoc />
    public Task<TodoItem> AddAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        return ExecuteAsync(tasks => tasks.Add(item), isWrite: true, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TodoItem>> AddRangeAsync(IEnumerable<TodoItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        return ExecuteAsync(tasks => tasks.AddRange(items), isWrite: true, cancellationToken);
    }

    /// <inheritdoc />
    public Task<TodoItem?> UpdateAsync(TodoItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        return ExecuteAsync(tasks => tasks.Update(item), isWrite: true, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid id, int? expectedVersion = null, CancellationToken cancellationToken = default) =>
        ExecuteAsync(tasks => tasks.Delete(id, expectedVersion), isWrite: true, cancellationToken);

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(tasks => tasks.Count, isWrite: false, cancellationToken);

    /// <summary>
    /// Zamkne soubor, načte z něj úkoly, provede nad nimi operaci a po zápisu soubor uloží.
    /// Chybějící nebo poškozený soubor se uloží i po čtení – jinak by každé čtení
    /// vložilo nová ukázková data s jinými identifikátory.
    /// <para>
    /// Soubor se znovu nečte, když ho od posledního přístupu této instance nikdo nezměnil.
    /// Na Windows totiž antivir prohledá čerstvě zapsaný soubor při otevření a jedno čtení
    /// pak trvá 5–10 ms; pod zátěží se tím fronta na zámek natáhne až nad 500 ms.
    /// Změnu (zápis jiné instance i ruční úpravu) instance pozná podle času poslední změny
    /// a velikosti <c>todos.json</c>. Kontroluje se pod zámkem souboru, takže se mezi kontrolou
    /// a operací nic nezmění. Předpokladem je souborový systém s časem změny aspoň na milisekundy
    /// (NTFS, ext4, svazky Dockeru), ne FAT.
    /// </para>
    /// </summary>
    private async Task<T> ExecuteAsync<T>(Func<TodoCollection, T> operation, bool isWrite, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _processLock.WaitAsync(cancellationToken);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken);

            var fileState = FileState.Of(_store.FilePath);
            var loaded = LoadFromSnapshotOrFile(fileState);

            // Kolekce si úkoly zkopíruje, takže operace snímek nezmění – ani když selže.
            var tasks = new TodoCollection(loaded ?? CreateStartingItems());

            cancellationToken.ThrowIfCancellationRequested();
            var result = operation(tasks);

            if (isWrite || loaded is null)
            {
                SaveAndRememberSnapshot(tasks.GetAll(), fileState);
            }

            return result;
        }
        finally
        {
            _processLock.Release();
        }
    }

    /// <summary>
    /// Úkoly, kterými začíná chybějící nebo poškozený soubor: ukázková data, pokud jsou zapnutá, jinak žádné.
    /// </summary>
    private IReadOnlyList<TodoItem> CreateStartingItems() =>
        _options.SeedSampleData ? TodoSampleData.Create(_timeProvider.GetUtcNow()) : [];

    /// <summary>
    /// Vrátí úkoly ze snímku, pokud se soubor od posledního přístupu této instance nezměnil;
    /// jinak je přečte ze souboru a zapamatuje si je jako nový snímek.
    /// Mění <c>_snapshot</c>, proto se smí volat jen pod <c>_processLock</c> a zámkem souboru.
    /// </summary>
    /// <param name="fileState">Stav souboru zjištěný pod zámkem souboru.</param>
    /// <returns>Úkoly, nebo <c>null</c>, pokud soubor neexistuje nebo je poškozený.</returns>
    private IReadOnlyList<TodoItem>? LoadFromSnapshotOrFile(FileState fileState)
    {
        if (_snapshot is { } snapshot && snapshot.FileState == fileState)
        {
            return snapshot.Items;
        }

        var loaded = _store.Load();
        _snapshot = loaded is null ? null : new Snapshot(fileState, loaded);
        return loaded;
    }

    /// <summary>
    /// Uloží úkoly do souboru a zapamatuje si je jako nový snímek. Starý snímek se zahodí ještě
    /// před zápisem, aby po neúspěšném uložení další operace soubor znovu přečetla a nespoléhala
    /// na snímek, který už nemusí platit.
    /// Mění <c>_snapshot</c>, proto se smí volat jen pod <c>_processLock</c> a zámkem souboru.
    /// </summary>
    /// <param name="items">Všechny úkoly po provedení operace.</param>
    /// <param name="fileState">Stav souboru před uložením – nový snímek musí mít novější čas změny.</param>
    private void SaveAndRememberSnapshot(IReadOnlyList<TodoItem> items, FileState fileState)
    {
        _snapshot = null;
        _store.Save(items);
        _snapshot = new Snapshot(EnsureNewerThan(fileState), items);
    }

    /// <summary>
    /// Vrátí stav právě uloženého souboru. Kdyby měl stejný čas změny jako soubor před zápisem
    /// (dva zápisy v jednom tiku hodin souborového systému), posune čas o milisekundu dopředu –
    /// jinak by jiná instance se starým snímkem změnu nepoznala, kdyby se shodovala i velikost.
    /// </summary>
    private FileState EnsureNewerThan(FileState previous)
    {
        var saved = FileState.Of(_store.FilePath);
        if (previous.Exists && saved.LastWriteTimeUtc <= previous.LastWriteTimeUtc)
        {
            File.SetLastWriteTimeUtc(_store.FilePath, previous.LastWriteTimeUtc.AddMilliseconds(1));
            saved = FileState.Of(_store.FilePath);
        }

        return saved;
    }

    /// <summary>Úkoly, jak je tato instance naposledy viděla, a stav souboru, ke kterému patří.</summary>
    private sealed record Snapshot(FileState FileState, IReadOnlyList<TodoItem> Items);

    /// <summary>Čas poslední změny a velikost souboru; každý zápis změní aspoň čas.</summary>
    private readonly record struct FileState(bool Exists, DateTime LastWriteTimeUtc, long Length)
    {
        public static FileState Of(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? new FileState(true, file.LastWriteTimeUtc, file.Length) : default;
        }
    }

    /// <summary>
    /// Otevře zámkový soubor <c>todos.json.lock</c> výhradně pro sebe. Dokud je otevřený,
    /// ostatní procesy ho otevřít nemohou a čekají. Soubor se po uvolnění nemaže –
    /// smazání by mohlo pustit dva procesy dovnitř současně.
    /// </summary>
    private async Task<FileStream> AcquireFileLockAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(_lockFilePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Čekání se měří skutečnými hodinami, ne přes TimeProvider – podvržený čas
        // v testech stojí a čekání by nikdy neskončilo.
        var waiting = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                return new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waiting.Elapsed < _lockTimeout)
            {
                // Soubor drží jiná instance – chvíli počkáme a zkusíme to znovu.
                await Task.Delay(LockRetryDelay, cancellationToken);
            }
            catch (IOException exception)
            {
                throw new TimeoutException(
                    $"Soubor {_lockFilePath} se nepodařilo zamknout do {_lockTimeout.TotalSeconds} s.", exception);
            }
        }
    }
}

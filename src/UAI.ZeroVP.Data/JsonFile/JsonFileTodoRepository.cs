using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.Extensions.Logging;
using UAI.ZeroVP.Data.Entities;

namespace UAI.ZeroVP.Data.JsonFile;

/// <summary>
/// Reads and writes the tasks in one JSON file, so they survive a restart of the app or the container.
/// <para>
/// This class only works with the file. It does not keep any tasks itself; that is the job of
/// <see cref="InMemory.InMemoryTodoRepository"/>, which uses it:
/// </para>
/// <list type="bullet">
/// <item><see cref="GetStoredItems"/> returns the tasks that are in the file.</item>
/// <item><see cref="Save"/> replaces the file with the given tasks.</item>
/// <item><see cref="LockFile"/> and <see cref="LockFileAsync"/> make sure that only one instance
/// of the API works with the file at a time, because all instances share it.</item>
/// </list>
/// </summary>
public sealed class JsonFileTodoRepository
{
    // The same JSON conventions as the API: camelCase names and enums as text, so people can read the file.
    // RespectNullableAnnotations rejects, for example, "title": null.
    // The encoder writes Czech letters as they are ("Úkol"), not as "Úkol".
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // How long to wait before trying the lock again when another instance holds it.
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(10);

    private readonly string _filePath;
    private readonly string _lockFilePath;
    private readonly TimeSpan _lockTimeout;
    private readonly ILogger<JsonFileTodoRepository> _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the repository for the file in <paramref name="options"/>.</summary>
    /// <param name="options">The file path (required) and how long to wait for the lock.</param>
    /// <param name="logger">Logs loading, saving and broken files.</param>
    /// <param name="timeProvider">The clock used in the name of the backup of a broken file.</param>
    public JsonFileTodoRepository(
        JsonFileTodoOptions options,
        ILogger<JsonFileTodoRepository> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.FilePath);
        ArgumentNullException.ThrowIfNull(logger);

        _filePath = options.FilePath;
        _lockFilePath = options.FilePath + ".lock";
        _lockTimeout = options.LockTimeout;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The path of the JSON file with the tasks.</summary>
    public string FilePath => _filePath;

    /// <summary>
    /// Returns the tasks that are in the file.
    /// </summary>
    /// <returns>
    /// The tasks, or <c>null</c> when the file does not exist yet or is broken.
    /// A broken file is renamed first, so that the next save does not overwrite it
    /// and someone can still look at it.
    /// </returns>
    public IReadOnlyList<TodoItem>? GetStoredItems()
    {
        if (!File.Exists(_filePath))
        {
            _logger.LogInformation("Task file {FilePath} does not exist yet.", _filePath);
            return null;
        }

        try
        {
            var items = Deserialize(File.ReadAllText(_filePath));
            // Debug, not Information: the file is read on every request.
            _logger.LogDebug("Loaded {Count} tasks from {FilePath}.", items.Count, _filePath);
            return items;
        }
        catch (JsonException exception)
        {
            var backupPath = BackupBrokenFile();
            _logger.LogError(
                exception,
                "Task file {FilePath} is corrupted and was moved to {BackupPath}. Reason: {Reason}",
                _filePath,
                backupPath,
                exception.Message);
            return null;
        }
    }

    /// <summary>
    /// Replaces the file with the given tasks.
    /// <para>
    /// The tasks are written to a temporary file first, which then replaces the real one.
    /// If the app stops in the middle of writing, the real file is still complete.
    /// </para>
    /// </summary>
    /// <param name="items">All tasks; the file will contain exactly these.</param>
    public void Save(IEnumerable<TodoItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var itemsToSave = items.ToList();
        CreateDirectoryOf(_filePath);

        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(itemsToSave, SerializerOptions));
        File.Move(tempPath, _filePath, overwrite: true);

        _logger.LogDebug("Saved {Count} tasks to {FilePath}.", itemsToSave.Count, _filePath);
    }

    /// <summary>
    /// Locks the file for this instance and returns the lock; disposing it unlocks the file.
    /// When another instance holds the lock, this waits (without blocking a thread) until it is free.
    /// Requests use this method.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <exception cref="TimeoutException">The lock was not free within <see cref="JsonFileTodoOptions.LockTimeout"/>.</exception>
    public async Task<IDisposable> LockFileAsync(CancellationToken cancellationToken = default)
    {
        var waiting = Stopwatch.StartNew();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileLock = TryLockFile(waiting.Elapsed);
            if (fileLock is not null)
            {
                return fileLock;
            }

            await Task.Delay(LockRetryDelay, cancellationToken);
        }
    }

    /// <summary>
    /// Same as <see cref="LockFileAsync"/>, but the calling thread sleeps while it waits.
    /// Used where waiting asynchronously is not possible: when the app starts and when it stops.
    /// </summary>
    /// <exception cref="TimeoutException">The lock was not free within <see cref="JsonFileTodoOptions.LockTimeout"/>.</exception>
    public IDisposable LockFile()
    {
        var waiting = Stopwatch.StartNew();

        while (true)
        {
            var fileLock = TryLockFile(waiting.Elapsed);
            if (fileLock is not null)
            {
                return fileLock;
            }

            Thread.Sleep(LockRetryDelay);
        }
    }

    /// <summary>
    /// Tries once to lock the file. The lock is the file <c>todos.json.lock</c>, opened so that nobody
    /// else can open it at the same time. The operating system releases it when the stream is closed,
    /// or when the process ends, even after a crash. The lock file is never deleted: deleting it
    /// could let two instances in at the same time.
    /// </summary>
    /// <param name="waitedSoFar">How long the caller has already waited.</param>
    /// <returns>The lock, or <c>null</c> when another instance holds it and there is still time to wait.</returns>
    private FileStream? TryLockFile(TimeSpan waitedSoFar)
    {
        CreateDirectoryOf(_lockFilePath);

        try
        {
            return new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (IsLockContention(exception))
        {
            if (waitedSoFar < _lockTimeout)
            {
                return null;
            }

            throw new TimeoutException(
                $"Soubor {_lockFilePath} se nepodařilo zamknout do {_lockTimeout.TotalSeconds} s.", exception);
        }
    }

    /// <summary>
    /// Tells whether the error means "another process has the lock file open", the only error worth
    /// waiting for. Other errors (full disk, missing path, no permission) are thrown right away.
    /// Windows reports a sharing or lock violation; Linux reports EAGAIN/EWOULDBLOCK (11).
    /// </summary>
    internal static bool IsLockContention(IOException exception)
    {
        var error = exception.HResult;
        return OperatingSystem.IsWindows()
            ? error is unchecked((int)0x80070020) or unchecked((int)0x80070021)
            : OperatingSystem.IsLinux() && error == 11;
    }

    /// <summary>
    /// Turns the text of the file into tasks. Anything that does not have the expected shape is
    /// reported as <see cref="JsonException"/>, so it is treated like a broken file.
    /// </summary>
    private static List<TodoItem> Deserialize(string json)
    {
        var items = JsonSerializer.Deserialize<List<TodoItem>>(json, SerializerOptions)
            ?? throw new JsonException("The file contains null instead of a list of tasks.");

        if (items.Any(item => item is null))
        {
            throw new JsonException("The list of tasks contains null.");
        }

        var duplicateId = items.GroupBy(item => item.Id).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (duplicateId is not null)
        {
            throw new JsonException($"The list of tasks contains the ID {duplicateId} more than once.");
        }

        foreach (var task in items)
        {
            var reason = !Enum.IsDefined(task.Priority) ? "priority is undefined"
                : task.Version < 0 ? "version is negative"
                : string.IsNullOrWhiteSpace(task.Title) ? "title is blank"
                : task.IsCompleted != task.CompletedAtUtc.HasValue ? "isCompleted and completedAtUtc disagree"
                : null;
            if (reason is not null)
            {
                throw new JsonException($"Task {task.Id}: {reason}.");
            }
        }

        return items;
    }

    /// <summary>
    /// Renames a broken file to, for example, <c>todos.json.corrupt-20261026T120000Z-&lt;unique id&gt;</c>
    /// and returns the new path. The unique id makes sure no earlier backup is overwritten.
    /// </summary>
    private string BackupBrokenFile()
    {
        var timestamp = _timeProvider.GetUtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var backupPath = $"{_filePath}.corrupt-{timestamp}-{Guid.NewGuid():N}";
        File.Move(_filePath, backupPath);
        return backupPath;
    }

    /// <summary>Creates the folder of <paramref name="path"/> if it does not exist yet.</summary>
    private static void CreateDirectoryOf(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}

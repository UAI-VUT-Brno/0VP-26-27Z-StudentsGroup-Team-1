using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.JsonFile;

namespace UAI.ZeroVP.Tests.Data;

/// <summary>Skutečné procesy koordinované přes standardní vstup a výstup, bez časových prodlev.</summary>
public sealed class JsonFileProcessTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uai-process-tests", Guid.NewGuid().ToString("N"));
    private readonly List<Process> _children = [];

    private string FilePath => Path.Combine(_directory, "todos.json");

    [Fact]
    public async Task SeparateProcesses_AdditionsAreSharedAndStaleUpdateIsRejected()
    {
        var first = await StartAsync();
        var second = await StartAsync();
        var a = new TodoItem { Id = Guid.NewGuid(), Title = "První", CreatedAtUtc = DateTimeOffset.UnixEpoch };
        var b = a with { Id = Guid.NewGuid(), Title = "Druhý" };

        // Oba příkazy se odešlou před čekáním na výsledek; oba zápisy musí zůstat zachovány.
        var additions = await Task.WhenAll(CommandAsync(first, "add " + JsonSerializer.Serialize(a)),
            CommandAsync(second, "add " + JsonSerializer.Serialize(b)));
        Assert.All(additions, result => Assert.Equal("added", result));
        Assert.Equal(2, await CreateRepository().CountAsync());
        var readFirst = JsonSerializer.Deserialize<TodoItem>(await CommandAsync(first, "read " + a.Id))!;
        var readSecond = JsonSerializer.Deserialize<TodoItem>(await CommandAsync(second, "read " + a.Id))!;
        Assert.Equal(a, readFirst);
        Assert.Equal(a, readSecond);
        Assert.Equal("updated", await CommandAsync(first, "update " + JsonSerializer.Serialize(readFirst with { Title = "Změna" })));
        Assert.Equal("conflict", await CommandAsync(second, "update " + JsonSerializer.Serialize(readSecond with { Title = "Zastaralá" })));
        var saved = await CreateRepository().GetByIdAsync(a.Id);
        Assert.NotNull(saved);
        Assert.Equal("Změna", saved.Title);
        Assert.Equal(1, saved.Version);
    }

    [Fact]
    public async Task SeparateProcess_ExitReleasesFileLock()
    {
        var child = await StartAsync();
        // Repozitář načte soubor už v konstruktoru, proto vzniká dřív, než druhý proces zamkne soubor.
        var repository = CreateRepository();
        Assert.Equal("locked", await CommandAsync(child, "lock"));
        var pending = repository.CountAsync();
        Assert.False(pending.IsCompleted);
        child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync().WaitAsync(Timeout);
        Assert.Equal(0, await pending.WaitAsync(Timeout));
    }

    private InMemoryTodoRepository CreateRepository()
    {
        var options = new JsonFileTodoOptions { FilePath = FilePath };
        return new InMemoryTodoRepository(
            new JsonFileTodoRepository(options, NullLogger<JsonFileTodoRepository>.Instance), initialItems: []);
    }

    private async Task<Process> StartAsync()
    {
        Directory.CreateDirectory(_directory);
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var worker = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../ProcessWorker/bin", configuration, "net10.0/UAI.ZeroVP.ProcessWorker.dll"));
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(worker);
        startInfo.ArgumentList.Add(FilePath);
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Proces se nepodařilo spustit.");
        _children.Add(process);
        Assert.Equal("ready", await process.StandardOutput.ReadLineAsync().WaitAsync(Timeout));
        return process;
    }

    private static async Task<string> CommandAsync(Process process, string command)
    {
        await process.StandardInput.WriteLineAsync(command).WaitAsync(Timeout);
        await process.StandardInput.FlushAsync().WaitAsync(Timeout);
        return await process.StandardOutput.ReadLineAsync().WaitAsync(Timeout)
            ?? throw new InvalidOperationException("Proces neodpověděl.");
    }

    public void Dispose()
    {
        foreach (var child in _children)
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit((int)Timeout.TotalMilliseconds);
            }
            child.Dispose();
        }
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using UAI.ZeroVP.Data.Abstractions;
using UAI.ZeroVP.Data.Entities;
using UAI.ZeroVP.Data.InMemory;
using UAI.ZeroVP.Data.JsonFile;

var options = new JsonFileTodoOptions { FilePath = args[0] };
var repository = new JsonFileTodoRepository(
    new JsonFileTodoStore(options, NullLogger<JsonFileTodoStore>.Instance),
    options, new InMemoryTodoOptions { SeedSampleData = false });
FileStream? heldLock = null;
Console.WriteLine("ready");
try
{
    while (await Console.In.ReadLineAsync() is { } line)
    {
        var command = line.Split(' ', 2);
        try
        {
            switch (command[0])
            {
                case "add":
                    var item = JsonSerializer.Deserialize<TodoItem>(command[1])!;
                    await repository.AddAsync(item);
                    Console.WriteLine("added");
                    break;
                case "read":
                    Console.WriteLine(JsonSerializer.Serialize(await repository.GetByIdAsync(Guid.Parse(command[1]))));
                    break;
                case "update":
                    await repository.UpdateAsync(JsonSerializer.Deserialize<TodoItem>(command[1])!);
                    Console.WriteLine("updated");
                    break;
                case "lock":
                    heldLock = new FileStream(args[0] + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    Console.WriteLine("locked");
                    break;
                default:
                    throw new InvalidOperationException("Neznámý příkaz.");
            }
        }
        catch (TodoConcurrencyException)
        {
            Console.WriteLine("conflict");
        }
    }
}
finally
{
    heldLock?.Dispose();
}

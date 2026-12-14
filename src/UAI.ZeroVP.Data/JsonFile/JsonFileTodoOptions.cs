namespace UAI.ZeroVP.Data.JsonFile;

/// <summary>
/// Settings of the JSON file with the tasks, from the "Todo:Storage" section of <c>appsettings.json</c>.
/// In a container they can be overridden by an environment variable, for example <c>Todo__Storage__FilePath=/data/todos.json</c>.
/// </summary>
public sealed class JsonFileTodoOptions
{
    /// <summary>The name of the section in <c>appsettings.json</c>.</summary>
    public const string SectionName = "Todo:Storage";

    /// <summary>
    /// The full path of the file with the tasks. Empty means no file: the tasks live only in memory.
    /// </summary>
    public string? FilePath { get; set; }

    /// <summary>
    /// How long an operation waits for another instance of the API to unlock the file before it fails.
    /// </summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(10);
}

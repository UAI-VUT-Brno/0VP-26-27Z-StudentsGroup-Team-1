namespace UAI.ZeroVP.Data.InMemory;

/// <summary>
/// Settings of the task repository from the "Todo" section of <c>appsettings.json</c>.
/// In a container they can be overridden by an environment variable, for example <c>Todo__SeedSampleData=false</c>.
/// </summary>
public sealed class InMemoryTodoOptions
{
    /// <summary>The name of the section in <c>appsettings.json</c>.</summary>
    public const string SectionName = "Todo";

    /// <summary>
    /// Start with sample tasks when there is nothing to load yet:
    /// always without a file, and with a file only when it does not exist yet.
    /// </summary>
    public bool SeedSampleData { get; set; } = true;
}

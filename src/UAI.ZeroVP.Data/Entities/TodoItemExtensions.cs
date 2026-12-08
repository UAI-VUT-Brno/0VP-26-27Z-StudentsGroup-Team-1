namespace UAI.ZeroVP.Data.Entities;

/// <summary>
/// Rozšiřující metody pro <see cref="TodoItem"/>. Patří sem členy, které record sám deklarovat nesmí.
/// </summary>
public static class TodoItemExtensions
{
    /// <summary>
    /// Vytvoří kopii úkolu – novou instanci se stejnými hodnotami. Repozitáře přes ni dál ukládají
    /// a vracejí oddělené instance, takže uložený úkol a úkol u volajícího nejsou tentýž objekt
    /// (u databázového úložiště tuto roli plní mapování na řádky tabulky).
    /// </summary>
    /// <remarks>
    /// Record nesmí deklarovat člen pojmenovaný <c>Clone</c> (chyba kompilátoru CS8859), proto je
    /// kopírování rozšiřující metodou a volání <c>item.Clone()</c> zůstává stejné. Všechny vlastnosti
    /// úkolu jsou hodnoty nebo neměnné řetězce, takže kopie přes <c>with { }</c> je úplná.
    /// </remarks>
    /// <param name="item">Úkol, který se má zkopírovat.</param>
    public static TodoItem Clone(this TodoItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return item with { };
    }
}

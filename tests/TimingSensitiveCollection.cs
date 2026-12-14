namespace UAI.ZeroVP.Tests;

/// <summary>
/// Testy s časovým limitem – čekání na zámek souboru nebo měření doby odezvy – neběží souběžně
/// s ostatními. Paralelně běžící testy spouštějí řadu serverů API a přetahují se s nimi o procesor
/// i disk; výsledek by pak závisel na zátěži počítače, ne na testovaném kódu.
/// </summary>
/// <remarks>
/// xUnit spustí kolekce s <c>DisableParallelization</c> až po všech paralelních testech, jednu po druhé.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingSensitiveCollection
{
    /// <summary>Název kolekce pro atribut <c>[Collection]</c>.</summary>
    public const string Name = "Timing-sensitive";
}

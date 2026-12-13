using System.Globalization;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace UAI.ZeroVP.API.Controllers;

/// <summary>
/// ETag úkolu a vyhodnocení hlavičky <c>If-Match</c> podle RFC 9110.
/// ETag je verze úkolu v uvozovkách, například <c>"3"</c>: každá změna úkolu verzi zvýší,
/// takže dvě odpovědi se stejným ETagem popisují stejný stav úkolu.
/// </summary>
public static class TodoETag
{
    /// <summary>Silný ETag pro danou verzi úkolu, například <c>"3"</c>.</summary>
    public static string For(int version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>
    /// Zda hlavička <c>If-Match</c> připouští existující úkol ve verzi <paramref name="currentVersion"/>.
    /// <c>*</c> připouští jakoukoli verzi. Ostatní hodnoty se porovnávají silně, takže slabý ETag
    /// (<c>W/"3"</c>) ani nesrozumitelná hodnota neodpovídá nikdy.
    /// </summary>
    /// <param name="ifMatch">Hodnoty hlavičky; jedna hlavička může obsahovat víc ETagů oddělených čárkou.</param>
    /// <param name="currentVersion">Verze uloženého úkolu.</param>
    public static bool Matches(StringValues ifMatch, int currentVersion)
    {
        if (!EntityTagHeaderValue.TryParseList(ifMatch, out var tags) || tags is null)
        {
            return false;
        }

        var current = new EntityTagHeaderValue(For(currentVersion));

        return tags.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(current, useStrongComparison: true));
    }
}

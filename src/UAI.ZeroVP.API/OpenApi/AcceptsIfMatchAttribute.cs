namespace UAI.ZeroVP.API.OpenApi;

/// <summary>
/// Akce vyhodnocuje hlavičku <c>If-Match</c>. <see cref="ConditionalRequestsOperationTransformer"/>
/// podle toho hlavičku popíše jako volitelný parametr operace v dokumentu OpenAPI.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AcceptsIfMatchAttribute : Attribute;

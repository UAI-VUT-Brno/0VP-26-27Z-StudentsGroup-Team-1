namespace UAI.ZeroVP.API.OpenApi;

/// <summary>
/// Akce vrací jeden úkol s hlavičkou <c>ETag</c>. <see cref="ConditionalRequestsOperationTransformer"/>
/// podle toho hlavičku popíše u odpovědí 200 a 201 v dokumentu OpenAPI.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ReturnsETagAttribute : Attribute;

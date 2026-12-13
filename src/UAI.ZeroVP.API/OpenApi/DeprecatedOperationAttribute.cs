namespace UAI.ZeroVP.API.OpenApi;

/// <summary>
/// Označí akci kontroleru jako zastaralou v dokumentu OpenAPI (<c>deprecated: true</c>).
/// Akce dál funguje kvůli stávajícím klientům. Na rozdíl od <see cref="ObsoleteAttribute"/>
/// nepřidá varování překladače kódu, který akci volá přímo (například testům).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DeprecatedOperationAttribute : Attribute;

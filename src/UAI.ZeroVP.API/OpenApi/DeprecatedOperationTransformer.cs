using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace UAI.ZeroVP.API.OpenApi;

/// <summary>
/// Operace, jejichž akce nese <see cref="DeprecatedOperationAttribute"/>, označí v dokumentu
/// jako zastaralé, aby klienti a Swagger UI viděli, že mají přejít na náhradu.
/// </summary>
public sealed class DeprecatedOperationTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (context.Description.ActionDescriptor.EndpointMetadata.OfType<DeprecatedOperationAttribute>().Any())
        {
            operation.Deprecated = true;
        }

        return Task.CompletedTask;
    }
}

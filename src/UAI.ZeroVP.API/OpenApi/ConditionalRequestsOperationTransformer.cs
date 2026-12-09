using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace UAI.ZeroVP.API.OpenApi;

/// <summary>
/// Popíše podmíněné požadavky: hlavičku <c>ETag</c> u odpovědí akcí s <see cref="ReturnsETagAttribute"/>
/// a parametr <c>If-Match</c> u akcí s <see cref="AcceptsIfMatchAttribute"/>. Generátor OpenAPI
/// hlavičky, které akce čte nebo nastavuje sama, z kódu nepozná.
/// </summary>
public sealed class ConditionalRequestsOperationTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;

        if (metadata.OfType<ReturnsETagAttribute>().Any())
        {
            AddETagHeader(operation);
        }

        if (metadata.OfType<AcceptsIfMatchAttribute>().Any())
        {
            AddIfMatchParameter(operation);
        }

        return Task.CompletedTask;
    }

    /// <summary>Úspěšná odpověď s úkolem nese jeho verzi v hlavičce <c>ETag</c>.</summary>
    private static void AddETagHeader(OpenApiOperation operation)
    {
        if (operation.Responses is null)
        {
            return;
        }

        foreach (var (statusCode, response) in operation.Responses)
        {
            if (statusCode is not ("200" or "201") || response is not OpenApiResponse concreteResponse)
            {
                continue;
            }

            concreteResponse.Headers ??= new Dictionary<string, IOpenApiHeader>();
            concreteResponse.Headers["ETag"] = new OpenApiHeader
            {
                Description = "Verze úkolu v uvozovkách, například \"3\". Pošlete ji v hlavičce If-Match, "
                              + "aby se změna uložila, jen pokud úkol mezitím nikdo nezměnil.",
                Required = true,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            };
        }
    }

    /// <summary>Volitelná hlavička <c>If-Match</c>; když neodpovídá aktuální verzi, API vrátí 412.</summary>
    private static void AddIfMatchParameter(OpenApiOperation operation)
    {
        operation.Parameters ??= new List<IOpenApiParameter>();
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "If-Match",
            In = ParameterLocation.Header,
            Required = false,
            Description = "ETag úkolu (například \"3\") nebo *. Když úkol tuto verzi nemá nebo neexistuje, "
                          + "API vrátí 412 Precondition Failed a nic nezmění.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }
}

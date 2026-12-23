using BandUp.Api.Endpoints.Writing;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BandUp.Api.Endpoints.Profile;

internal sealed class PrivateProfileResponse;

internal sealed class ProfileOpenApiFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<PrivateProfileResponse>().Any()) { return; }
        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(WritingOpenApiFilter.SessionScheme, context.Document)] = [],
        });
        if (context.ApiDescription.HttpMethod is "PATCH" or "POST" or "DELETE")
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                In = ParameterLocation.Header, Name = "X-Requested-With", Required = true,
                Description = "Send bandup to satisfy the cookie-session CSRF check.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
        }
        foreach (var response in operation.Responses?.Values.OfType<OpenApiResponse>() ?? [])
        {
            response.Headers ??= new Dictionary<string, IOpenApiHeader>();
            response.Headers["Cache-Control"] = new OpenApiHeader
            {
                Description = "Private profile response: no-store.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            };
        }
    }
}

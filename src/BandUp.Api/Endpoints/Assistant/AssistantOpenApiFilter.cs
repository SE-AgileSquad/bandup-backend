using BandUp.Api.Endpoints.Writing;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BandUp.Api.Endpoints.Assistant;

internal sealed class AssistantOpenApiFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<AssistantRequestMetadata>().Any())
        {
            return;
        }

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(WritingOpenApiFilter.SessionScheme, context.Document)] = [],
        });
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "X-Requested-With", In = ParameterLocation.Header, Required = true,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            Description = "Send bandup with the authenticated session cookie.",
        });
        operation.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Description = "UTF-8 JSON up to 8,192 bytes.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/json"] = new()
                {
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        Required = new HashSet<string> { "question" },
                        AdditionalPropertiesAllowed = false,
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["question"] = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 1024 },
                        },
                    },
                },
            },
        };
    }
}

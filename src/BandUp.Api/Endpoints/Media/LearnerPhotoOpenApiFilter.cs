using BandUp.Api.Endpoints.Writing;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BandUp.Api.Endpoints.Media;

internal sealed class LearnerPhotoOpenApiFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<PrivateLearnerPhotoResponse>().Any()) { return; }
        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(WritingOpenApiFilter.SessionScheme, context.Document)] = [],
        });
        if (operation.Responses?.TryGetValue("200", out var success) == true && success is OpenApiResponse response)
        {
            response.Content = new Dictionary<string, OpenApiMediaType>();
            foreach (string type in new[] { "image/jpeg", "image/png", "image/webp" })
            {
                response.Content[type] = new OpenApiMediaType
                { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } };
            }
        }
        foreach (var item in operation.Responses?.Values.OfType<OpenApiResponse>() ?? [])
        {
            item.Headers ??= new Dictionary<string, IOpenApiHeader>();
            item.Headers["Cache-Control"] = new OpenApiHeader
            {
                Description = "private, no-store",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            };
        }
    }
}

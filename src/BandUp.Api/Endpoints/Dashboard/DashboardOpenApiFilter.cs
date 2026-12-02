using BandUp.Api.Endpoints.Writing;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BandUp.Api.Endpoints.Dashboard;

internal sealed class DashboardReadResponse;

internal sealed class DashboardOpenApiFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<DashboardReadResponse>().Any())
        {
            return;
        }

        operation.Security ??= [];
        if (operation.Security.Count == 0)
        {
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(WritingOpenApiFilter.SessionScheme, context.Document)] = [],
            });
        }

        if (operation.Parameters?.FirstOrDefault(parameter => parameter.Name == "timeZone") is OpenApiParameter timeZone)
        {
            timeZone.Description = "Learner's IANA timezone, for example Asia/Tehran. Omit it for UTC.";
        }

        foreach (OpenApiResponse response in operation.Responses?.Values.OfType<OpenApiResponse>() ?? [])
        {
            response.Headers ??= new Dictionary<string, IOpenApiHeader>();
            response.Headers["Cache-Control"] = new OpenApiHeader
            {
                Description = "Personalized response. The value is no-store.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            };
        }
    }
}

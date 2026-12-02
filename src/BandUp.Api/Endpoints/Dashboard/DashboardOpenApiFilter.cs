using BandUp.Api.Endpoints.Writing;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BandUp.Api.Endpoints.Dashboard;

internal sealed class PrivateLearnerResponse;

internal sealed class DashboardOpenApiFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<PrivateLearnerResponse>().Any())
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

        if (context.ApiDescription.HttpMethod == HttpMethods.Put && operation.RequestBody is null)
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                In = ParameterLocation.Header, Name = "X-Requested-With", Required = true,
                Description = "Send bandup to satisfy the cookie-session CSRF check.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new()
                    {
                        Schema = new OpenApiSchema { Type = JsonSchemaType.Object },
                    },
                },
            };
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

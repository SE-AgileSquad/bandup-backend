using System.Net;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class SwaggerTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Root_Redirects_To_Swagger_When_Enabled()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        HttpResponseMessage response = await client.GetAsync("/");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri("/swagger", UriKind.Relative));
    }

    [Fact]
    public async Task Swagger_Document_Is_Available_When_Enabled()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/swagger/v1/swagger.json");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/json");
    }
}

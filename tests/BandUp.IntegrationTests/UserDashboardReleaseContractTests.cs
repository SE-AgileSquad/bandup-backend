using System.Net;
using System.Text.Json;
using BandUp.Infrastructure;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    private static async Task AssertReleaseOpenApiAsync(HttpClient client)
    {
        using JsonDocument document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", Ct));
        JsonElement paths = document.RootElement.GetProperty("paths");
        JsonElement session = document.RootElement.GetProperty("components").GetProperty("securitySchemes")
            .GetProperty("WritingSession");
        Assert.Equal("cookie", session.GetProperty("in").GetString());
        Assert.Equal("bu_at", session.GetProperty("name").GetString());

        string[] routes = [Url, .. ReadingWidgets.Select(widget => "/api/dashboard/" + widget),
            "/api/dashboard/latest-writing", ReviewsUrl, StudyTimeUrl, VocabularyDue];
        foreach (string route in routes)
        {
            JsonElement operation = paths.GetProperty(route).GetProperty("get");
            JsonElement security = Assert.Single(operation.GetProperty("security").EnumerateArray());
            Assert.True(security.TryGetProperty("WritingSession", out _), route);
            JsonElement timeZone = Assert.Single(operation.GetProperty("parameters").EnumerateArray(),
                parameter => parameter.GetProperty("name").GetString() == "timeZone");
            Assert.Equal("query", timeZone.GetProperty("in").GetString());
            Assert.False(timeZone.TryGetProperty("required", out JsonElement required) && required.GetBoolean());
            Assert.False(operation.TryGetProperty("requestBody", out _));
            foreach (string code in new[] { "200", "400", "401", "500" })
            {
                Assert.True(operation.GetProperty("responses").GetProperty(code).GetProperty("headers")
                    .TryGetProperty("Cache-Control", out _), route);
            }
        }

        using HttpResponseMessage due = await client.GetAsync(VocabularyDue, Ct);
        Assert.Equal(HttpStatusCode.OK, due.StatusCode);
        Assert.True(due.Headers.CacheControl!.NoStore);
        using HttpResponseMessage invalid = await client.GetAsync(VocabularyDue + "?timeZone=", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.True(invalid.Headers.CacheControl!.NoStore);
    }

    private static async Task<T> ReadExampleAsync<T>(HttpResponseMessage response, string? example)
    {
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        if (example is not null)
        {
            AssertExampleShape(example, json.RootElement);
        }
        return json.RootElement.Deserialize<T>(JsonSerialization.Options)!;
    }

    private static void AssertExampleShape(string name, JsonElement actual)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "BandUp.sln")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root.FullName, "docs", "dashboard", "examples", name + ".json")));
        Compare(fixture.RootElement, actual, name);

        static void Compare(JsonElement expected, JsonElement value, string path)
        {
            // IDs, timestamps, text and metric values come from the scenario's own database records.
            if (expected.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                Assert.True(value.ValueKind is JsonValueKind.True or JsonValueKind.False, path);
                return;
            }
            Assert.True(expected.ValueKind == value.ValueKind,
                $"{path} expected {expected.ValueKind}, got {value.ValueKind}.");
            if (expected.ValueKind == JsonValueKind.Object)
            {
                Assert.Equal(expected.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal),
                    value.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
                foreach (JsonProperty property in expected.EnumerateObject())
                {
                    Compare(property.Value, value.GetProperty(property.Name), $"{path}.{property.Name}");
                }
            }
            else if (expected.ValueKind == JsonValueKind.Array)
            {
                Assert.True(expected.GetArrayLength() == value.GetArrayLength(), path);
                for (int index = 0; index < expected.GetArrayLength(); index++)
                {
                    Compare(expected[index], value[index], $"{path}[{index}]");
                }
            }
        }
    }
}

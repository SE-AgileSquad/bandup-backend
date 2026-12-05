using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Content.Admin;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Identity;
using BandUp.Infrastructure;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AdminVocabularyTests(BandUpTestEnvironment environment)
{
    private const string Words = "/api/admin/vocabulary";

    [Theory]
    [InlineData(Role.Admin)]
    [InlineData(Role.SuperAdmin)]
    public async Task Admin_Can_Create_Read_Search_Edit_And_Delete_Shared_Words(Role role)
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, role);
        using HttpClient other = await ClientAsync(factory, Role.Admin);
        string marker = Guid.NewGuid().ToString("N");
        string first = await CreateAsync(client, Words, Input($"  {marker} Alpha  "));
        string second = await CreateAsync(client, Words, Input($"{marker} Beta"));
        AdminVocabularyDto word = await ReadWordAsync(other, first);
        word.Word.ShouldBe($"{marker} Alpha");
        word.Paraphrase.ShouldBe("similar expression");
        word.ContextSentence.ShouldBe("A complete example sentence.");
        word.IsActive.ShouldBeTrue();
        var page = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>(
            $"{Words}?search=%20{marker.ToUpperInvariant()}%20&pageSize=1");
        page!.TotalCount.ShouldBe(2);
        page.Items.Single().Id.ShouldBe(word.Id);
        var next = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>(
            $"{Words}?search={marker}&pageSize=1&page=2");
        next!.Items.Single().Word.ShouldBe($"{marker} Beta");
        var pastEnd = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>(
            $"{Words}?search={marker}&page=2147483647&pageSize=100");
        pastEnd!.Items.ShouldBeEmpty();
        await ChangeAsync(other, HttpMethod.Put, first, Input($"{marker} Changed"));
        (await ReadWordAsync(client, first)).Word.ShouldBe($"{marker} Changed");
        await ChangeAsync(client, HttpMethod.Delete, first, new { });
        await StatusAsync(client, HttpMethod.Get, first, null, HttpStatusCode.NotFound);
        await ChangeAsync(client, HttpMethod.Delete, second, new { });
    }

    [Fact]
    public async Task Search_Is_A_Literal_Case_Insensitive_Substring_Of_Word_Only()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, Role.Admin);
        string marker = Guid.NewGuid().ToString("N");
        string path = await CreateAsync(client, Words, new { word = $"Before{marker}%_After", paraphrase = marker, contextSentence = marker });
        await CreateAsync(client, Words, new { word = $"Other{marker}", paraphrase = marker, contextSentence = marker });
        var page = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>(
            $"{Words}?search={Uri.EscapeDataString(marker.ToUpperInvariant() + "%_")}");
        page!.Items.Single().Id.ShouldBe((await ReadWordAsync(client, path)).Id);
        string onlyParaphrase = Guid.NewGuid().ToString("N");
        await CreateAsync(client, Words, new { word = "different " + Guid.NewGuid(), paraphrase = onlyParaphrase, contextSentence = onlyParaphrase });
        var empty = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>($"{Words}?search={onlyParaphrase}");
        empty!.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Required_Fields_And_Global_Word_Uniqueness_Are_Enforced()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, Role.Admin);
        string marker = Guid.NewGuid().ToString("N");
        string first = await CreateAsync(client, Words, Input(marker));
        await StatusAsync(client, HttpMethod.Post, Words, Input(" " + marker.ToUpperInvariant() + " "), HttpStatusCode.Conflict);
        string second = await CreateAsync(client, Words, Input(Guid.NewGuid().ToString("N")));
        await StatusAsync(client, HttpMethod.Put, second, Input(marker), HttpStatusCode.Conflict);
        foreach (var input in new[]
        {
            new { word = " ", paraphrase = "p", contextSentence = "s" },
            new { word = "w", paraphrase = " ", contextSentence = "s" },
            new { word = "w", paraphrase = "p", contextSentence = " " },
        })
        {
            await StatusAsync(client, HttpMethod.Post, Words, input, HttpStatusCode.BadRequest);
            await StatusAsync(client, HttpMethod.Put, first, input, HttpStatusCode.BadRequest);
        }
        await StatusAsync(client, HttpMethod.Get, Words + "/" + Guid.NewGuid(), null, HttpStatusCode.NotFound);
        await StatusAsync(client, HttpMethod.Put, Words + "/" + Guid.NewGuid(), Input(marker), HttpStatusCode.NotFound);
        await StatusAsync(client, HttpMethod.Delete, Words + "/" + Guid.NewGuid(), new { }, HttpStatusCode.NotFound);
        (await ReadWordAsync(client, first)).Word.ShouldBe(marker);
    }

    [Fact]
    public async Task Question_Mappings_Are_Replaced_Cleared_And_Returned_In_Details_And_Revisions()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, Role.Admin);
        Guid a = (await ReadWordAsync(client, await CreateAsync(client, Words, Input(Guid.NewGuid().ToString("N"))))).Id;
        Guid b = (await ReadWordAsync(client, await CreateAsync(client, Words, Input(Guid.NewGuid().ToString("N"))))).Id;
        string passage = await PassageAsync(client);
        string question = await CreateAsync(client, passage + "/questions", QuestionInput([a, b]));
        var details = await ReadQuestionAsync(client, question);
        details.VocabularyIds.Order().ShouldBe(new[] { a, b }.Order());
        (await PassageDetailsAsync(client, passage)).Questions.Single().VocabularyIds.ShouldBe(details.VocabularyIds);
        var before = await PassageDetailsAsync(client, passage);
        await ChangeAsync(client, HttpMethod.Put, question, QuestionInput([b]));
        (await ReadQuestionAsync(client, question)).VocabularyIds.ShouldBe(new[] { b });
        (await PassageDetailsAsync(client, passage)).UpdatedAt!.Value.ShouldBeGreaterThan(before.UpdatedAt!.Value);
        // Missing vocabularyIds on an existing client preserves the selection.
        await ChangeAsync(client, HttpMethod.Put, question, new { prompt = "The gardens are funded.", sortOrder = 1,
            correctAnswer = "True", explanation = "The source confirms funding.", evidenceSentence = "The gardens are funded.", isVerified = true });
        (await ReadQuestionAsync(client, question)).VocabularyIds.ShouldBe(new[] { b });
        await ChangeAsync(client, HttpMethod.Put, question, QuestionInput([]));
        (await ReadQuestionAsync(client, question)).VocabularyIds.ShouldBeEmpty();
        await ChangeAsync(client, HttpMethod.Put, question, QuestionInput([a, b]));
        await ChangeAsync(client, HttpMethod.Post, passage + "/publish", new { reviewConfirmed = true });
        await StatusAsync(client, HttpMethod.Put, question, QuestionInput([]), HttpStatusCode.Conflict);
        // Referenced words become inactive, but still survive the revision with the same IDs.
        await ChangeAsync(client, HttpMethod.Delete, Words + "/" + a, new { });
        string revision = await CreateAsync(client, passage + "/revisions", new { });
        var copy = await PassageDetailsAsync(client, revision);
        copy.Questions.Single().VocabularyIds.Order().ShouldBe(new[] { a, b }.Order());
        copy.Questions.Single().AnswerKey!.IsVerified.ShouldBeFalse();
        await ChangeAsync(client, HttpMethod.Delete, revision + "/questions/" + copy.Questions.Single().Id, new { });
        (await PassageDetailsAsync(client, revision)).Questions.ShouldBeEmpty();
        (await ReadQuestionAsync(client, question)).VocabularyIds.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Mapping_Validation_Is_Atomic_And_Inactive_Words_Cannot_Be_Newly_Linked()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, Role.Admin);
        string marker = Guid.NewGuid().ToString("N");
        string wordPath = await CreateAsync(client, Words, Input(marker));
        Guid id = (await ReadWordAsync(client, wordPath)).Id;
        string passage = await PassageAsync(client);
        string question = await CreateAsync(client, passage + "/questions", QuestionInput([id]));
        foreach (Guid[] ids in new[] { new[] { Guid.NewGuid() }, new[] { Guid.Empty }, new[] { id, id } })
        {
            await StatusAsync(client, HttpMethod.Post, passage + "/questions", QuestionInput(ids), HttpStatusCode.BadRequest);
            await StatusAsync(client, HttpMethod.Put, question, QuestionInput(ids), HttpStatusCode.BadRequest);
            (await ReadQuestionAsync(client, question)).VocabularyIds.ShouldBe(new[] { id });
            (await ReadQuestionAsync(client, question)).AnswerKey!.IsVerified.ShouldBeTrue();
            (await PassageDetailsAsync(client, passage)).Questions.Count.ShouldBe(1);
        }
        await ChangeAsync(client, HttpMethod.Delete, wordPath, new { });
        await ChangeAsync(client, HttpMethod.Delete, wordPath, new { });
        (await ReadWordAsync(client, wordPath)).IsActive.ShouldBeFalse();
        var hidden = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>($"{Words}?search={marker}");
        hidden!.Items.ShouldBeEmpty();
        var visible = await client.GetFromJsonAsync<PagedResult<AdminVocabularyDto>>($"{Words}?search={marker}&includeInactive=true");
        visible!.Items.Single().Id.ShouldBe(id);
        await StatusAsync(client, HttpMethod.Post, passage + "/questions", QuestionInput([id]), HttpStatusCode.BadRequest);
        await ChangeAsync(client, HttpMethod.Put, question, QuestionInput([id]));
        await ChangeAsync(client, HttpMethod.Put, wordPath, Input(marker + " edited"));
        (await ReadWordAsync(client, wordPath)).IsActive.ShouldBeFalse();
        await ChangeAsync(client, HttpMethod.Put, question, QuestionInput([]));
        await StatusAsync(client, HttpMethod.Put, question, QuestionInput([id]), HttpStatusCode.BadRequest);
        await ChangeAsync(client, HttpMethod.Delete, wordPath, new { });
        await StatusAsync(client, HttpMethod.Get, wordPath, null, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task Learners_And_Anonymous_Clients_Cannot_Manage_The_Catalog(bool authenticated, HttpStatusCode expected)
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = authenticated ? await ClientAsync(factory, Role.User) : factory.CreateClient();
        string item = Words + "/" + Guid.NewGuid();
        await StatusAsync(client, HttpMethod.Get, Words, null, expected);
        await StatusAsync(client, HttpMethod.Get, item, null, expected);
        await StatusAsync(client, HttpMethod.Post, Words, Input("word"), expected);
        await StatusAsync(client, HttpMethod.Put, item, Input("word"), expected);
        await StatusAsync(client, HttpMethod.Delete, item, new { }, expected);
    }

    [Fact]
    public async Task Session_Mutations_Still_Require_The_Csrf_Header()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, Role.Admin);
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        await StatusAsync(client, HttpMethod.Post, Words, Input("word"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Deleting_A_Word_Waits_For_A_Concurrent_Question_Mapping_And_Preserves_It()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = await ClientAsync(factory, Role.Admin);
        string wordPath = await CreateAsync(client, Words, Input(Guid.NewGuid().ToString("N")));
        Guid wordId = (await ReadWordAsync(client, wordPath)).Id;
        string passagePath = await PassageAsync(client);
        string questionPath = await CreateAsync(client, passagePath + "/questions", QuestionInput([]));
        var details = await ReadQuestionAsync(client, questionPath);
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var passage = await new EfAdminPassageStore(db).LoadForUpdateAsync(details.PassageId, default);
        (await new EfAdminVocabularyStore(db).CanMapAsync([wordId], [], default)).ShouldBeTrue();
        passage!.Questions.Single().SetVocabulary([wordId]);
        Task deletion = ChangeAsync(client, HttpMethod.Delete, wordPath, new { });
        try
        {
            await using var observer = new Npgsql.NpgsqlConnection(environment.MigratedConnectionString);
            await observer.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            bool waiting;
            do
            {
                await using var command = new Npgsql.NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%vocabulary.words%' AND pid <> pg_backend_pid())", observer);
                waiting = (bool)(await command.ExecuteScalarAsync(timeout.Token))!;
                if (!waiting)
                {
                    await Task.Delay(20, timeout.Token);
                }
            } while (!waiting);
            deletion.IsCompleted.ShouldBeFalse();
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        finally
        {
            await transaction.DisposeAsync();
            await deletion.WaitAsync(TimeSpan.FromSeconds(15));
        }
        (await ReadWordAsync(client, wordPath)).IsActive.ShouldBeFalse();
        (await ReadQuestionAsync(client, questionPath)).VocabularyIds.ShouldBe(new[] { wordId });
    }

    private static object Input(string word) => new { word, paraphrase = " similar expression ", contextSentence = " A complete example sentence. " };
    private static object QuestionInput(Guid[] ids) => new { type = "TrueFalseNotGiven", prompt = "The gardens are funded.", sortOrder = 1,
        correctAnswer = "True", explanation = "The source confirms funding.", evidenceSentence = "The gardens are funded.", isVerified = true, vocabularyIds = ids };
    private static Task<string> PassageAsync(HttpClient client) => CreateAsync(client, "/api/admin/passages", new
    { title = "Gardens", body = "The gardens are funded.", sourceNote = "BandUp", usageBasis = "Original content" });
    private static async Task<AdminVocabularyDto> ReadWordAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<AdminVocabularyDto>(path, JsonSerialization.Options))!;
    private static async Task<QuestionDetails> ReadQuestionAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<QuestionDetails>(path, JsonSerialization.Options))!;
    private static async Task<PassageDetails> PassageDetailsAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<PassageDetails>(path, JsonSerialization.Options))!;
    private static async Task<string> CreateAsync(HttpClient client, string path, object input)
    {
        using var response = await client.PostAsJsonAsync(path, input);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return response.Headers.Location!.OriginalString;
    }
    private static Task ChangeAsync(HttpClient client, HttpMethod method, string path, object input) =>
        StatusAsync(client, method, path, input, HttpStatusCode.NoContent);
    private static async Task StatusAsync(HttpClient client, HttpMethod method, string path, object? input, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(method, path);
        if (input is not null)
        {
            request.Content = JsonContent.Create(input);
        }
        using var response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
    }
    private async Task<HttpClient> ClientAsync(BandUpApiFactory factory, Role role)
    {
        var now = TimeProvider.System.GetUtcNow();
        var actor = User.Create($"{Guid.NewGuid():N}@example.test", "Vocabulary editor", "test-hash", now);
        actor.ChangeRole(role);
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        db.Users.Add(actor);
        await db.SaveChangesAsync();
        var client = factory.CreateClient();
        string token = factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(actor.Id, role.ToString(), now).Value;
        client.DefaultRequestHeaders.Add("Cookie", $"bu_at={token}");
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }
}
